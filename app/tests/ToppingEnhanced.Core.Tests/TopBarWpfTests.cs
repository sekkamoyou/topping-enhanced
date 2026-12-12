using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using ToppingEnhanced.App;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

internal static class TopBarWpfTests
{
    // Uses the existing preview STA. No hardware or user configuration is opened.
    internal static void VerifyCaption()
    {
        var resource = Application.GetResourceStream(new Uri(
            "/ToppingEnhanced.App;component/Assets/topping-wordmark.png", UriKind.Relative));
        Assert.NotNull(resource);
        using (var stream = resource.Stream)
            Assert.Equal("ED4DB97A5423509196AE547610FCB080B9462CD718CBCA0013A5B2794E999E43",
                Convert.ToHexString(SHA256.HashData(stream)));

        foreach (var (language, disconnected, reconnecting, help) in new[]
        {
            ("en", "Disconnected", "Reconnecting…", "Connected to E2x2 OTG using TUSBAudio 5.74."),
            ("ko", "연결 끊김", "다시 연결 중…", "TUSBAudio 5.74로 E2x2 OTG에 연결되어 있습니다.")
        })
        {
            var window = new MainWindow(preview: true, previewLanguage: language);
            try
            {
                var root = window.PreviewContent;
                var caption = window.PreviewCaptionBar;
                var logo = Assert.IsType<Image>(window.FindName("CaptionWordmark"));
                var title = Assert.IsType<TextBlock>(window.FindName("CaptionTitle"));
                var dot = Assert.IsType<Ellipse>(window.FindName("ConnectionDot"));
                var connection = Assert.IsType<TextBlock>(window.FindName("ConnectionText"));
                var toast = Assert.IsType<Border>(window.FindName("NoticeToast"));
                var toastText = Assert.IsType<TextBlock>(window.FindName("ToastText"));
                var dismiss = Assert.IsType<Button>(window.FindName("ToastDismissButton"));
                var toastAccent = Assert.IsType<Ellipse>(window.FindName("ToastAccent"));
                var closeGlyph = Assert.IsType<System.Windows.Shapes.Path>(dismiss.Content);
                Assert.False(toastAccent.IsHitTestVisible);
                Assert.False(dismiss.Focusable);
                var deck = Assert.IsType<ContentControl>(window.FindName("HardwareHost"));
                Assert.Null(window.FindName("NoticeText"));
                Assert.Same(root, toast.Parent);
                Assert.Equal(Visibility.Collapsed, toast.Visibility);
                Assert.Empty(toastText.Text);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(toastText));
                Assert.Equal(language == "ko" ? "알림 닫기" : "Dismiss notification", AutomationProperties.GetName(dismiss));

                Assert.Equal("TOPPING Enhanced Mixer", window.Title);
                Assert.Equal(window.Title, AutomationProperties.GetName(window));
                Assert.Equal("Enhanced Mixer", title.Text);
                Assert.Equal("E2x2 OTG", connection.Text);
                Assert.Equal(language == "ko" ? "연결됨" : "Connected", AutomationProperties.GetItemStatus(connection));
                Assert.Equal(help, connection.ToolTip);
                Assert.Equal(help, AutomationProperties.GetHelpText(connection));
                Assert.Equal(window.FindResource("GreenTone"), dot.Fill);
                Assert.NotNull(window.Icon);
                Assert.True(window.QaHasWordmark);
                Assert.False(WindowChrome.GetIsHitTestVisibleInChrome(logo));
                Assert.False(WindowChrome.GetIsHitTestVisibleInChrome(title));
                Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(connection));

                Rect Bounds(FrameworkElement item) => new(item.TranslatePoint(new Point(), caption), item.RenderSize);
                void Layout(int width, int height)
                {
                    root.Measure(new Size(width, height));
                    root.Arrange(new Rect(0, 0, width, height));
                    root.UpdateLayout();
                }

                foreach (var (width, height) in new[] { (1080, 640), (1320, 800) })
                {
                    Layout(width, height);
                    Assert.Equal(44, caption.ActualHeight);
                    Assert.InRange(Bounds(logo).Height, 11, 12);
                    Assert.InRange(Math.Abs(Bounds(logo).Width / Bounds(logo).Height - 280d / 36), 0, .5);
                    double center = caption.ActualHeight / 2;
                    Assert.All(new FrameworkElement[] { logo, title, dot, connection }, item =>
                    {
                        var box = Bounds(item);
                        double target = item == title ? center - 1 : center;
                        Assert.InRange(box.Top + box.Height / 2, target - .5, target + .5);
                    });
                    Assert.True(Bounds(logo).Right < Bounds(title).Left);
                    Assert.True(Bounds(title).Right < Bounds(dot).Left);
                    Assert.True(Bounds(dot).Right < Bounds(connection).Left);
                    Assert.True(Bounds(connection).Right < Bounds(window.QaModeButton).Left);

                    // Draw the same logical caption into 100% and 150% raster targets.
                    foreach (int dpi in new[] { 96, 144 })
                    {
                        double scale = dpi / 96d;
                        var raster = new RenderTargetBitmap((int)(width * scale), (int)(caption.ActualHeight * scale),
                            dpi, dpi, PixelFormats.Pbgra32);
                        raster.Render(caption);
                        var logoBounds = Bounds(logo);
                        var region = new Int32Rect((int)Math.Ceiling(logoBounds.Left * scale), (int)Math.Floor(logoBounds.Top * scale),
                            (int)Math.Floor(logoBounds.Width * scale), (int)Math.Ceiling(logoBounds.Height * scale));
                        int stride = region.Width * 4;
                        var pixels = new byte[stride * region.Height];
                        raster.CopyPixels(region, pixels, stride, 0);
                        Assert.True(Enumerable.Range(0, pixels.Length / 4).Count(pixel =>
                            pixels[pixel * 4] >= 128 && pixels[pixel * 4 + 1] >= 128 && pixels[pixel * 4 + 2] >= 128) > 100);
                    }
                }

                window.QaShowNotice("WorkspaceRead", "Main");
                Assert.Equal(L10n.Format("WorkspaceRead", "Main"), toastText.Text);
                Assert.Equal(window.FindResource("MutedTone"), toastAccent.Fill);
                AssertToastAtBothSizes(singleLine: true);
                Dismiss();
                Assert.Equal(Visibility.Collapsed, toast.Visibility);

                Layout(1080, 640);
                var deckBounds = Bounds(deck);
                long before = Environment.TickCount64;
                window.QaShowDisconnected(reconnecting: false);
                Layout(1080, 640);
                AssertOffline(disconnected, "DeviceOfflineNotice");
                Assert.Equal(deckBounds, Bounds(deck));
                AssertToastPlacement(1080, 640);
                long firstDeadline = Assert.IsType<long>(window.QaNoticeDeadline);
                Assert.InRange(firstDeadline - before, 5000, 6000);
                window.QaExpireNotice(firstDeadline - 1);
                Assert.Equal(Visibility.Visible, toast.Visibility);
                window.QaExpireNotice(firstDeadline);
                Assert.Equal(Visibility.Collapsed, toast.Visibility);
                window.QaShowDisconnected(reconnecting: false);
                Assert.Equal(Visibility.Collapsed, toast.Visibility);

                window.QaShowDisconnected();
                AssertOffline(reconnecting, "DeviceReconnectingNotice");
                Layout(1320, 800);
                AssertToastPlacement(1320, 800);
                var expanded = Bounds(toast);
                window.SetHardwareExpanded(false);
                Layout(1320, 800);
                Assert.Equal(expanded, Bounds(toast));
                window.SetHardwareExpanded(true);

                Dismiss();
                Assert.Equal(Visibility.Collapsed, toast.Visibility);
                window.QaShowDisconnected();
                Assert.Equal(Visibility.Collapsed, toast.Visibility);
                window.QaShowReconnected();
                Assert.Equal("E2x2 OTG", connection.Text);
                Assert.Equal(help, connection.ToolTip);
                Assert.Equal(window.FindResource("GreenTone"), dot.Fill);
                Assert.Equal(L10n.Text("DeviceReconnectedNotice"), toastText.Text);
                Assert.Equal(window.FindResource("GreenTone"), toastAccent.Fill);
                AssertToastAtBothSizes(singleLine: true);

                long recoveryDeadline = Assert.IsType<long>(window.QaNoticeDeadline);
                window.QaShowNotice("StreamMixRestartBlocked", "AudioHost.exe");
                Assert.Null(window.QaNoticeDeadline);
                string critical = L10n.Format("StreamMixRestartBlocked", "AudioHost.exe");
                Assert.Equal(critical, toastText.Text);
                window.QaShowDisconnected();
                window.QaShowReconnected();
                window.QaExpireNotice(recoveryDeadline + 1000);
                Assert.Equal(Visibility.Visible, toast.Visibility);
                Assert.Equal(critical, toastText.Text);
                Assert.Equal(TextWrapping.Wrap, toastText.TextWrapping);
                Assert.Equal(window.FindResource("AmberTone"), toastAccent.Fill);
                AssertToastAtBothSizes(singleLine: false);
                Assert.True(toastText.ActualHeight > 30);
                Dismiss();
                window.QaShowNotice("StreamMixRestartBlocked", "AudioHost.exe");
                Assert.Equal(Visibility.Collapsed, toast.Visibility);

                void Dismiss() => dismiss.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, dismiss));

                void AssertToastAtBothSizes(bool singleLine)
                {
                    foreach (var (width, height) in new[] { (1080, 640), (1320, 800) })
                    {
                        Layout(width, height);
                        AssertToastPlacement(width, height);
                        var box = Bounds(toast);
                        var accent = Bounds(toastAccent);
                        var message = Bounds(toastText);
                        var glyph = Bounds(closeGlyph);
                        var hitArea = Bounds(dismiss);
                        if (singleLine) Assert.Equal(46, box.Height);
                        else Assert.True(box.Height > 46);
                        Assert.Equal(new Size(5, 5), accent.Size);
                        Assert.Equal(6, accent.Left - box.Left);
                        Assert.Equal(6, accent.Top - box.Top);
                        Assert.Equal(14, message.Left - box.Left);
                        Assert.Equal(14, box.Right - glyph.Right);
                        Assert.Equal(12, glyph.Left - message.Right);
                        double center = box.Top + box.Height / 2;
                        Assert.InRange(message.Top + message.Height / 2 - center, -1.5, -.5);
                        Assert.InRange(glyph.Top + glyph.Height / 2 - center, -.5, .5);
                        Assert.Equal(3, message.Left - accent.Right);
                        Assert.Equal(new Size(28, 24), hitArea.Size);

                        var point = new Point(hitArea.Left - box.Left + 4, center - box.Top);
                        var hit = VisualTreeHelper.HitTest(toast, point)?.VisualHit;
                        while (hit is not null && hit != dismiss) hit = VisualTreeHelper.GetParent(hit);
                        Assert.Same(dismiss, hit);
                    }
                }

                void AssertToastPlacement(int width, int height)
                {
                    var bounds = Bounds(toast);
                    Assert.InRange(bounds.Width, 1, 368);
                    Assert.Equal(width - 20, bounds.Right);
                    Assert.Equal(height - 18, bounds.Bottom);
                    Assert.True(bounds.Top > caption.ActualHeight);
                    var outside = VisualTreeHelper.HitTest(root, new Point(bounds.Left - 4, bounds.Top + 6))?.VisualHit;
                    for (var current = outside; current is not null; current = VisualTreeHelper.GetParent(current))
                        Assert.NotSame(toast, current);
                }

                void AssertOffline(string status, string key)
                {
                    Assert.Equal("E2x2 OTG", connection.Text);
                    Assert.Equal(window.FindResource("DimTone"), dot.Fill);
                    Assert.Equal(L10n.Text(key), connection.ToolTip);
                    Assert.Equal(connection.ToolTip, AutomationProperties.GetHelpText(connection));
                    Assert.Equal(status, AutomationProperties.GetItemStatus(window));
                    Assert.Equal(status, AutomationProperties.GetItemStatus(connection));
                    Assert.Equal(L10n.Text(key), toastText.Text);
                    Assert.Equal(window.FindResource("AmberTone"), toastAccent.Fill);
                }
            }
            finally { window.Close(); }
        }
    }
}
