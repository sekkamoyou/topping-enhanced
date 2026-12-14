using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ToppingEnhanced.Core.Hardware;

namespace ToppingEnhanced.Core.Native;

public sealed class TusbAudioException(string operation, uint status)
    : IOException($"{operation} returned 0x{status:X8}.")
{
    public uint Status { get; } = status;
    public bool IsDisconnected => IsDisconnectStatus(Status);
    internal static bool IsDisconnectStatus(uint value) => value is 0xEE000033 or 0xEE000048 or 0xEE000049;
}

public sealed class TusbDriverUnavailableException() : IOException("The TOPPING API DLL differs from the audited 5.74.0.0 build.");

public sealed class TusbAudioApi : IDisposable
{
    public const string AuditedVersion = "5.74.0.0";
    private const string AuditedHash = "EFBEE7F3984829C7BD2A0550F954BF929D381675CF712F925BB8B239A5679DE2";
    private static readonly Regex DevicePattern = new(@"^USB\\VID_152A&PID_8756\\[^\\]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Enumeration and property calls use the same native DLL state.
    private static readonly Lock NativeGate = new();
    private static NativeSession? shared;
    private readonly NativeSession session;
    private bool disposed;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint NoArgs();
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint OpenDevice(uint index, out uint handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint Identify(uint handle, [Out] byte[] buffer, uint characters);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint Property(uint handle, nint bytes, uint length);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint CloseDevice(uint handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint GetUIntForHandle(uint device, out uint value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint GetUInt(out uint value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint Rates(uint device, uint capacity, [Out] uint[] rates, out uint count);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint GetAsioData(uint index, [Out] byte[] data);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint SetRate(uint device, uint hertz);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint SetBuffer(uint instance, uint hertz, uint frames, uint driverOptions);

    private sealed record NativeSession(nint Library, uint Handle, string InstanceId, string Version, Property Get, Property Set, CloseDevice Close)
    {
        public int References { get; set; } = 1;
        public bool Invalid { get; set; }
    }

    public string InstanceId => session.InstanceId;
    public string Version => session.Version;

    public TusbAudioApi(string? expectedInstance = null)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("The TOPPING DSP API requires a Windows x64 process.");

        lock (NativeGate)
        {
            // EnumerateDevices rebuilds the DLL's handle table, invalidating every earlier handle in this process.
            if (shared is { } existing)
            {
                if (existing.Invalid) throw new TusbAudioException("OpenDevice", 0xEE000048);
                if (expectedInstance is not null && !existing.InstanceId.Equals(expectedInstance, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The requested E2x2 OTG instance differs from the open device.");
                existing.References++;
                session = existing;
            }
            else session = shared = OpenSession(expectedInstance);
        }
    }

    private static NativeSession OpenSession(string? expectedInstance)
    {
        string dll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "TOPPING Pro", "USB Audio Device Driver", "x64", "ToppingProUsbAudioapi_x64.dll");
        string version = FileVersionInfo.GetVersionInfo(dll).FileVersion ?? "";
        if (version != AuditedVersion || Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dll))) != AuditedHash)
            throw new TusbDriverUnavailableException();

        nint library = NativeLibrary.Load(dll);
        uint handle = 0;
        CloseDevice? close = null;
        try
        {
            close = Resolve<CloseDevice>(library, "CloseDevice");
            var get = Resolve<Property>(library, "GetDspProperty");
            var set = Resolve<Property>(library, "SetDspProperty");
            Check(Resolve<NoArgs>(library, "EnumerateDevices")(), "EnumerateDevices");
            var open = Resolve<OpenDevice>(library, "OpenDeviceByIndex");
            var identify = Resolve<Identify>(library, "GetDeviceInstanceIdString");
            uint count = Resolve<NoArgs>(library, "GetDeviceCount")();
            string instance = "";
            for (uint index = 0; index < count; index++)
            {
                if (open(index, out uint opened) != 0 || opened == 0) continue;
                bool retain = false;
                try
                {
                    var buffer = new byte[2048];
                    if (identify(opened, buffer, (uint)buffer.Length / 2) != 0) continue;
                    string id = Encoding.Unicode.GetString(buffer).Split('\0', 2)[0];
                    if (!DevicePattern.IsMatch(id) ||
                        (expectedInstance is not null && !id.Equals(expectedInstance, StringComparison.OrdinalIgnoreCase))) continue;
                    if (handle != 0) throw new IOException("Multiple E2x2 OTG devices are available.");
                    handle = opened;
                    instance = id;
                    retain = true;
                }
                finally { if (!retain) close(opened); }
            }
            if (handle == 0) throw new IOException("E2x2 OTG is disconnected or unavailable.");
            return new(library, handle, instance, version, get, set, close);
        }
        catch
        {
            if (handle != 0) close!(handle);
            NativeLibrary.Free(library);
            throw;
        }
    }

    public void Get(byte[] packet) => Invoke(session.Get, packet, "GetDspProperty");
    public void Set(byte[] packet) => Invoke(session.Set, packet, "SetDspProperty");

    public HardwareDriverState ReadHardwareState()
    {
        lock (NativeGate)
        {
            EnsureOpen();
            CheckDevice(Resolve<GetUIntForHandle>("GetCurrentSampleRate")(session.Handle, out uint rate), "GetCurrentSampleRate");
            uint[] rates = new uint[32];
            CheckDevice(Resolve<Rates>("GetSupportedSampleRates")(session.Handle, (uint)rates.Length, rates, out uint count), "GetSupportedSampleRates");
            if (count > rates.Length) throw new InvalidDataException("The driver returned an invalid sample-rate count.");
            var (_, info) = ReadAsioCore();
            uint sizes = ReadDword(info, 0x20);
            if (sizes > (info.Length - 0x24) / 4) throw new InvalidDataException("The driver returned an invalid ASIO buffer count.");
            return new(InstanceId, Version, (int)rate, (int)ReadDword(info, 0x1C),
                Array.AsReadOnly(rates.Take((int)count).Select(x => (int)x).ToArray()),
                Array.AsReadOnly(Enumerable.Range(0, (int)sizes).Select(i => (int)ReadDword(info, 0x24 + 4 * i)).ToArray()));
        }
    }

    public void SetHardwareSampleRate(int hertz)
    {
        lock (NativeGate)
        {
            if (!ReadHardwareState().SampleRates.Contains(hertz)) throw new ArgumentOutOfRangeException(nameof(hertz));
            CheckDevice(Resolve<SetRate>("SetSampleRate")(session.Handle, (uint)hertz), "SetSampleRate");
        }
    }

    public void SetHardwareBufferSize(int frames)
    {
        lock (NativeGate)
        {
            if (!ReadHardwareState().BufferSizes.Contains(frames)) throw new ArgumentOutOfRangeException(nameof(frames));
            var (instance, info) = ReadAsioCore();
            // The vendor passes ASIO state fields +0x04 and +0x10 through unchanged.
            Check(Resolve<SetBuffer>("SetASIOBufferPreferredSize")(instance, ReadDword(info, 4), (uint)frames,
                ReadDword(info, 0x10)), "SetASIOBufferPreferredSize");
        }
    }

    private (uint Instance, byte[] Info) ReadAsioCore()
    {
        Check(Resolve<GetUInt>("GetASIOInstanceCount")(out uint count), "GetASIOInstanceCount");
        if (count != 1) throw new IOException("Expected the single TOPPING ASIO instance for the attached E2x2 OTG.");
        byte[] details = new byte[0x150];
        Check(Resolve<GetAsioData>("GetASIOInstanceDetails")(0, details), "GetASIOInstanceDetails");
        uint instance = ReadDword(details, 0x80);
        byte[] info = new byte[0xC4];
        Check(Resolve<GetAsioData>("GetASIOInstanceInfo")(instance, info), "GetASIOInstanceInfo");
        return (instance, info);
    }

    private static uint ReadDword(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));

    private unsafe void Invoke(Property method, byte[] packet, string name)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (packet.Length < 8) throw new ArgumentException("A DSP property header requires eight bytes.", nameof(packet));
        uint property = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4));
        lock (NativeGate)
        {
            EnsureOpen();
            // The native call uses the packet synchronously for input and output.
            fixed (byte* buffer = packet)
            {
                uint status = method(session.Handle, (nint)buffer, (uint)packet.Length);
                if (status != 0) CheckDevice(status, $"{name} (DSP property {property})");
            }
        }
    }

    private T Resolve<T>(string export) where T : Delegate => Resolve<T>(session.Library, export);

    private static T Resolve<T>(nint library, string export) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, "TUSBAUDIO_" + export));

    private void CheckDevice(uint status, string operation)
    {
        if (TusbAudioException.IsDisconnectStatus(status)) session.Invalid = true;
        Check(status, operation);
    }

    internal void Invalidate()
    {
        lock (NativeGate) session.Invalid = true;
    }

    private void EnsureOpen()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (session.Invalid) throw new TusbAudioException("Device", 0xEE000048);
    }

    private static void Check(uint status, string operation)
    {
        if (status != 0) throw new TusbAudioException(operation, status);
    }

    public void Dispose()
    {
        lock (NativeGate)
        {
            if (disposed) return;
            disposed = true;
            if (--session.References != 0) return;
            if (ReferenceEquals(shared, session)) shared = null;
            session.Close(session.Handle);
            NativeLibrary.Free(session.Library);
        }
    }
}
