using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace ToppingEnhanced.App;

internal sealed class DeviceNotifications : IDisposable
{
    private const int DeviceChange = 0x0219;
    private const int DeviceNodesChanged = 0x0007;
    private const int DeviceArrival = 0x8000;
    private const int DeviceRemovalComplete = 0x8004;
    private readonly HwndSource source;
    private readonly Action changed;
    private readonly nint registration;

    public DeviceNotifications(HwndSource source, Action changed)
    {
        this.source = source;
        this.changed = changed;
        source.AddHook(OnMessage);
        var filter = new InterfaceFilter { Size = Marshal.SizeOf<InterfaceFilter>(), Type = 5 };
        // DEVICE_NOTIFY_ALL_INTERFACE_CLASSES also covers the independent hardware HID interface.
        registration = RegisterDeviceNotification(source.Handle, ref filter, 4);
    }

    private nint OnMessage(nint handle, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == DeviceChange && IsTopologyEvent((int)wParam)) changed();
        return 0;
    }

    internal static bool IsTopologyEvent(int value) => value is DeviceArrival or DeviceRemovalComplete or DeviceNodesChanged;

    public void Dispose()
    {
        if (registration != 0) UnregisterDeviceNotification(registration);
        if (!source.IsDisposed) source.RemoveHook(OnMessage);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InterfaceFilter
    {
        public int Size, Type, Reserved;
        public Guid Class;
        public short Name;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint RegisterDeviceNotification(nint recipient, ref InterfaceFilter filter, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterDeviceNotification(nint registration);
}
