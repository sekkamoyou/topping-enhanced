using System;
using System.Threading;
using System.Runtime.InteropServices;

namespace ToppingEnhanced.App;

// Single-threaded shared-mode probe. Each activation has its own stream and event.
internal sealed class Wasapi : IDisposable
{
    private const uint EventCallback = 0x40000, Loopback = 0x20000;
    private readonly IAudioClient3 client;
    private readonly nint format;
    private bool running;
    public AutoResetEvent Ready { get; } = new(false);
    public int Rate { get; }
    public int Channels { get; }
    public uint Capacity { get; private set; }
    public uint Default { get; }
    public uint Step { get; }
    public uint Min { get; }
    public uint Max { get; }
    public IRender? Render { get; private set; }
    public ICapture? Capture { get; private set; }

    public Wasapi(string id)
    {
        var devices = (IEnumDevices)new DeviceEnumerator();
        try
        {
            devices.GetDevice(id, out var device);
            try
            {
                device.Activate(typeof(IAudioClient3).GUID, 23, 0, out client);
            }
            finally { Marshal.ReleaseComObject(device); }
        }
        finally { Marshal.ReleaseComObject(devices); }

        try
        {
            client.GetMixFormat(out format);
            Rate = Marshal.ReadInt32(format, 4);
            Channels = Marshal.ReadInt16(format, 2);
            int tag = (ushort)Marshal.ReadInt16(format);
            bool ieee = tag == 3 || (tag == 0xfffe && Marshal.ReadInt16(format, 16) >= 22 &&
                Marshal.PtrToStructure<Guid>(format + 24) == new Guid("00000003-0000-0010-8000-00aa00389b71"));
            if (!ieee || Marshal.ReadInt16(format, 14) != 32 || Channels != 2 ||
                Marshal.ReadInt16(format, 12) != 8 || Rate is < 8000 or > 192000)
                throw new NotSupportedException("This probe requires a stereo float32 endpoint mix.");
            client.GetSharedModeEnginePeriod(format, out var normal, out var step, out var min, out var max);
            (Default, Step, Min, Max) = (normal, step, min, max);
        }
        catch { Dispose(); throw; }
    }

    public uint Current()
    {
        client.GetCurrentSharedModeEnginePeriod(out var active, out var frames);
        try
        {
            if (Marshal.ReadInt32(active, 4) != Rate)
                throw new InvalidOperationException("The engine rate changed during the run.");
            return frames;
        }
        finally { Marshal.FreeCoTaskMem(active); }
    }

    public void Start(bool capture = false, bool loopback = false, uint? requested = null)
    {
        if (requested is uint frames)
        {
            if (frames < Min || frames > Max || frames % Step != 0)
                throw new ArgumentException("Unsupported shared-mode period.");
            client.InitializeSharedAudioStream(EventCallback, frames, format, 0);
        }
        else client.Initialize(0, EventCallback | (loopback ? Loopback : 0), 0, 0, format, 0);
        client.SetEventHandle(Ready.SafeWaitHandle.DangerousGetHandle());
        client.GetBufferSize(out uint size);
        Capacity = size;
        if (capture)
        {
            client.GetService(typeof(ICapture).GUID, out var service);
            Capture = (ICapture)service;
        }
        else
        {
            client.GetService(typeof(IRender).GUID, out var service);
            Render = (IRender)service;
            Silence();
        }
        client.Start();
        running = true;
    }

    public uint Available()
    {
        client.GetCurrentPadding(out uint padding);
        return checked(Capacity - padding);
    }

    public void Silence()
    {
        uint n = Available();
        if (n == 0) return;
        Render!.GetBuffer(n, out _);
        Render.ReleaseBuffer(n, 2);
    }

    public void Stop()
    {
        if (running) Marshal.ThrowExceptionForHR(client.Stop());
        running = false;
    }

    public void Dispose()
    {
        if (running) _ = client.Stop();
        if (Render != null) Marshal.ReleaseComObject(Render);
        if (Capture != null) Marshal.ReleaseComObject(Capture);
        Marshal.ReleaseComObject(client);
        Marshal.FreeCoTaskMem(format);
        Ready.Dispose();
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class DeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumDevices
    {
        void EnumAudioEndpoints();
        void GetDefaultAudioEndpoint();
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        void Activate(in Guid id, int context, nint parameters, out IAudioClient3 client);
    }

    // Unused methods reserve their native vtable slots.
    [ComImport, Guid("7ED4EE07-8E67-4CD4-8C1A-2B7A5987AD42"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient3
    {
        void Initialize(int mode, uint flags, long duration, long period, nint format, nint session);
        void GetBufferSize(out uint size);
        void GetStreamLatency();
        void GetCurrentPadding(out uint frames);
        void IsFormatSupported();
        void GetMixFormat(out nint format);
        void GetDevicePeriod();
        void Start();
        [PreserveSig] int Stop();
        void Reset();
        void SetEventHandle(nint handle);
        void GetService(in Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        void IsOffloadCapable();
        void SetClientProperties();
        void GetBufferSizeLimits();
        void GetSharedModeEnginePeriod(nint format, out uint normal, out uint step, out uint min, out uint max);
        void GetCurrentSharedModeEnginePeriod(out nint format, out uint period);
        void InitializeSharedAudioStream(uint flags, uint period, nint format, nint session);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IRender
    {
        void GetBuffer(uint frames, out nint data);
        void ReleaseBuffer(uint frames, uint flags);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ICapture
    {
        void GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong qpc);
        void ReleaseBuffer(uint frames);
        void GetNextPacketSize(out uint frames);
    }
}
