using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;

namespace ToppingEnhanced.App;

internal static class MainWindowChrome
{
    private const int WmSettingChange = 0x001A;
    private const int WmWindowPosChanged = 0x0047;
    private const int WmDisplayChange = 0x007E;
    private const int WmNcHitTest = 0x0084;
    private const int WmDpiChanged = 0x02E0;
    internal const int HtClient = 1;
    internal const int HtCaption = 2;

    internal static void Attach(Window window, HwndSource source, FrameworkElement content, FrameworkElement caption)
    {
        var chrome = WindowChrome.GetWindowChrome(window);
        DispatcherOperation? pending = null;

        void UpdateMargin()
        {
            if (source.IsDisposed) return;
            if (window.WindowState == WindowState.Maximized)
            {
                if (source.CompositionTarget is not { } target || !TryGetBounds(source.Handle, out var client, out var workArea))
                    return;
                var scale = target.TransformToDevice;
                content.Margin = ContentMargin(window.WindowState, client, workArea, new DpiScale(scale.M11, scale.M22));
            }
            else
            {
                content.Margin = default;
            }
        }

        void QueueMarginUpdate()
        {
            if (pending?.Status != DispatcherOperationStatus.Pending)
                pending = window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateMargin));
        }

        window.StateChanged += (_, _) =>
        {
            UpdateMargin();
            QueueMarginUpdate();
        };

        source.AddHook((nint hwnd, int message, nint wParam, nint lParam, ref bool handled) =>
        {
            if (message is WmWindowPosChanged or WmDpiChanged or WmDisplayChange or WmSettingChange)
                QueueMarginUpdate();

            if (message != WmNcHitTest || caption.ActualHeight <= 0) return 0;

            var point = caption.PointFromScreen(new Point(unchecked((short)(long)lParam), unchecked((short)((long)lParam >> 16))));
            bool inCaption = new Rect(caption.RenderSize).Contains(point) &&
                point.X < caption.ActualWidth && point.Y < caption.ActualHeight;
            // Let the full button surface handle clicks, including the parts
            // that touch the normal window's top and right resize borders.
            if (inCaption && caption.InputHitTest(point) is { } hit && WindowChrome.GetIsHitTestVisibleInChrome(hit))
            {
                handled = true;
                return HtClient;
            }

            bool maximized = window.WindowState == WindowState.Maximized;
            var resize = chrome.ResizeBorderThickness;
            double left = maximized ? 0 : resize.Left;
            double right = caption.ActualWidth - (maximized ? 0 : resize.Right);
            if (point.X < left || point.X >= right) return 0;

            // WindowChrome measures its caption from the HWND's resize border. Align the
            // native hit-test band with the visible caption after the maximized inset.
            if (maximized && inCaption)
            {
                handled = true;
                return HtCaption;
            }

            if (point.Y >= caption.ActualHeight && point.Y < chrome.CaptionHeight + resize.Top)
            {
                handled = true;
                return HtClient;
            }
            return 0;
        });
        QueueMarginUpdate();
    }

    internal static Size InitialSize(Size desired, Size minimum, Size workArea) =>
        new(Fit(desired.Width, minimum.Width, workArea.Width), Fit(desired.Height, minimum.Height, workArea.Height));

    private static double Fit(double desired, double minimum, double workArea) =>
        workArea < desired ? Math.Max(minimum, Math.Floor(workArea * .92)) : desired;

    internal static Thickness ContentMargin(WindowState state, Int32Rect client, Int32Rect workArea, DpiScale dpi)
    {
        if (state != WindowState.Maximized) return default;

        // Crop only the physical overhang. Windows already accounts for taskbars
        // and its own frame when it chooses the maximized window rectangle.
        return new Thickness(
            Math.Max(0, workArea.X - client.X) / dpi.DpiScaleX,
            Math.Max(0, workArea.Y - client.Y) / dpi.DpiScaleY,
            Math.Max(0, client.X + client.Width - workArea.X - workArea.Width) / dpi.DpiScaleX,
            Math.Max(0, client.Y + client.Height - workArea.Y - workArea.Height) / dpi.DpiScaleY);
    }

    internal static bool TryGetBounds(nint hwnd, out Int32Rect client, out Int32Rect workArea)
    {
        client = workArea = default;
        nint monitor = MonitorFromWindow(hwnd, 2); // MONITOR_DEFAULTTONEAREST
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var origin = new NativePoint();
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref info) || !GetClientRect(hwnd, out var rect) ||
            !ClientToScreen(hwnd, ref origin))
            return false;

        client = new(origin.X, origin.Y, rect.Right - rect.Left, rect.Bottom - rect.Top);
        workArea = new(info.Work.Left, info.Work.Top, info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public int Flags;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hwnd, out NativeRect rect);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint hwnd, ref NativePoint point);
}
