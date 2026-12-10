using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ToppingEnhanced.Core.Hardware;

public sealed class Win32HidTransport : IHidTransport
{
    private const uint ReadAccess = 0x80000000;
    private const uint WriteAccess = 0x40000000;
    private readonly FileStream input;
    private FileStream? output;
    private readonly bool readOnly;

    public string DevicePath { get; }

    public Win32HidTransport(bool readOnly = false)
    {
        this.readOnly = readOnly;
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        DevicePath = FindInterface();
        var handle = Open(DevicePath, ReadAccess);
        try
        {
            ValidateCollection(handle);
            input = new FileStream(handle, FileAccess.Read, bufferSize: 1, isAsync: true);
        }
        catch { handle.Dispose(); throw; }
    }

    public ValueTask<int> ReadAsync(Memory<byte> report, CancellationToken cancellationToken) =>
        input.ReadAsync(report, cancellationToken);

    public ValueTask WriteAsync(ReadOnlyMemory<byte> report, CancellationToken cancellationToken)
    {
        if (readOnly) throw new InvalidOperationException("The HID connection is read-only.");
        cancellationToken.ThrowIfCancellationRequested();
        if (report.Length != E2x2OtgHidProtocol.ReportLength) throw new ArgumentException("Expected a 17-byte HID report.");
        // The backend serializes writes. Create a shared write handle only on an explicitly armed action.
        output ??= new FileStream(Open(DevicePath, WriteAccess), FileAccess.Write, bufferSize: 1, isAsync: true);
        return output.WriteAsync(report, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await input.DisposeAsync().ConfigureAwait(false);
        if (output is not null) await output.DisposeAsync().ConfigureAwait(false);
    }

    private static string FindInterface()
    {
        Guid hidClass = new("4d1e55b2-f16f-11cf-88cb-001111000030");
        for (int attempt = 0; attempt < 3; attempt++)
        {
            CheckCm(CM_Get_Device_Interface_List_SizeW(out uint length, ref hidClass, null, 0));
            char[] names = new char[checked((int)length)];
            uint status = CM_Get_Device_Interface_ListW(ref hidClass, null, names, length, 0);
            if (status == 0x1A) continue; // CR_BUFFER_SMALL: the interface list changed.
            CheckCm(status);
            string[] matching = new string(names).Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(path =>
                path.StartsWith(@"\\?\hid#vid_152a&pid_8756&", StringComparison.OrdinalIgnoreCase) &&
                path.Contains("&mi_04#", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matching.Length == 1) return matching[0];
            throw new IOException(matching.Length == 0 ? "E2x2 OTG HID interface is disconnected." : "Multiple E2x2 OTG HID interfaces are present.");
        }
        throw new IOException("The HID interface list changed during enumeration.");
    }

    private static void CheckCm(uint status)
    {
        if (status != 0) throw new IOException($"HID interface enumeration failed (CONFIGRET 0x{status:X}).");
    }

    private static SafeFileHandle Open(string path, uint access)
    {
        var handle = CreateFileW(path, access, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new IOException($"Shared HID open failed: {new Win32Exception(error).Message}");
    }

    private static void ValidateCollection(SafeFileHandle handle)
    {
        byte[] attributes = new byte[12];
        attributes[0] = 12;
        if (!HidD_GetAttributes(handle, attributes) || BitConverter.ToUInt16(attributes, 4) != 0x152A ||
            BitConverter.ToUInt16(attributes, 6) != 0x8756 || BitConverter.ToUInt16(attributes, 8) != 0x0110)
            throw new IOException("The HID device differs from the audited E2x2 OTG revision 0x0110.");
        if (!HidD_GetPreparsedData(handle, out nint data)) throw new IOException("The HID descriptor could not be read.");
        try
        {
            byte[] caps = new byte[64];
            if (HidP_GetCaps(data, caps) != 0x00110000 || BitConverter.ToUInt16(caps, 0) != 0 ||
                BitConverter.ToUInt16(caps, 2) != 1 || BitConverter.ToUInt16(caps, 4) != 17 ||
                BitConverter.ToUInt16(caps, 6) != 17 || BitConverter.ToUInt16(caps, 8) != 0)
                throw new IOException("The HID report descriptor differs from the audited E2x2 OTG collection.");
        }
        finally { HidD_FreePreparsedData(data); }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid kind, string? device, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_ListW(ref Guid kind, string? device, [Out] char[] names, uint length, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint options, IntPtr template);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetAttributes(SafeFileHandle handle, [In, Out] byte[] attributes);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out nint data);
    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(nint data, [Out] byte[] caps);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(nint data);
}
