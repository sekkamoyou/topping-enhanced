using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using ToppingEnhanced.Core.Endpoints;

namespace ToppingEnhanced.App;

internal sealed class WindowsEndpointAccess : IAudioEndpointAccess, IEndpointVisibilityController
{
    private const int ReadOnly = 0, ReadWrite = 2;
    private const int NotFound = unchecked((int)0x80070490);
    private const int AccessDenied = unchecked((int)0x80070005);
    private const int StorageAccessDenied = unchecked((int)0x80030005);
    private const int NotImplemented = unchecked((int)0x80004001);
    private const int InvalidArgument = unchecked((int)0x80070057);
    private const int Fail = unchecked((int)0x80004005);
    private const string AudioRegistry = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\";
    private static readonly PropertyKey Description = new("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
    private static readonly PropertyKey Friendly = new("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
    private static readonly PropertyKey InterfaceFriendly = new("026e516e-b814-414b-83cd-856d6feF4822", 2);
    private static readonly PropertyKey Association = new("1da5d803-d492-4edd-8c23-e0c0ffee7f0e", 2);
    private static readonly PropertyKey Instance = new("b3f8fa53-0004-438e-9003-51a46e139bfc", 2);
    private static readonly PropertyKey Pin = new("233164c8-1b2c-4c7d-bc68-b671687a2567", 1);

    public bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public IReadOnlyList<AudioEndpoint> ReadEndpoints() =>
        ReadEndpointStates().Select(entry => entry.Endpoint).ToArray();

    public IReadOnlyList<VirtualEndpointState> ReadVirtualEndpoints(string deviceInstance) =>
        ReadEndpointStates().Where(entry => SupportsVisibility(entry.Endpoint.Key) &&
            string.Equals(UsbInstance(entry.Endpoint), deviceInstance, StringComparison.OrdinalIgnoreCase)).ToArray();

    private static List<VirtualEndpointState> ReadEndpointStates()
    {
        var result = new List<VirtualEndpointState>();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            Check(enumerator.EnumAudioEndpoints(2, (uint)(EndpointState.Active | EndpointState.Disabled), out var devices));
            try
            {
                Check(devices.GetCount(out uint count));
                for (uint index = 0; index < count; index++)
                {
                    if (devices.Item(index, out var device) < 0) continue;
                    try
                    {
                        if (device.GetState(out uint state) >= 0 && state is (uint)EndpointState.Active or (uint)EndpointState.Disabled &&
                            device.GetId(out string id) >= 0 && Read(device, id) is { } endpoint)
                            result.Add(new(endpoint, (EndpointState)state));
                    }
                    finally { Release(device); }
                }
            }
            finally { Release(devices); }
        }
        finally { Release(enumerator); }
        return result;
    }

    private static AudioEndpoint? Read(IMMDevice device, string id)
    {
        if (device.OpenPropertyStore(ReadOnly, out var store) < 0) return null;
        try
        {
            return new(id, Get(store, Description), Get(store, Friendly), Get(store, InterfaceFriendly),
                Get(store, Association), Get(store, Instance), Get(store, Pin));
        }
        finally { Release(store); }
    }

    public EndpointWriteResult SetDescription(AudioEndpoint endpoint, string name)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            int hr = enumerator.GetDevice(endpoint.Id, out var device);
            if (hr < 0) return new(hr);
            try
            {
                if (!IsCurrentEndpoint(device, endpoint, out _)) return new(NotFound);
                var value = new PropVariant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(name) }; // VT_LPWSTR
                try
                {
                    int open = device.OpenPropertyStore(ReadWrite, out var store);
                    hr = open;
                    if (hr >= 0)
                    {
                        try
                        {
                            hr = store.SetValue(Description, ref value);
                            if (hr >= 0) hr = store.Commit();
                        }
                        finally { Release(store); }
                    }
                    if (hr >= 0 && Read(device, endpoint.Id)?.Description == name) return new(hr, open);
                    if (!IsElevated) return new(hr < 0 ? hr : Fail, open);

                    // Windows can expose endpoint descriptions as read-only through the public
                    // store even when it grants STGM_READWRITE. The audio policy service owns that property.
                    if (hr < 0 && hr is not (AccessDenied or StorageAccessDenied or NotImplemented or InvalidArgument or Fail))
                        return new(hr, open);
                    hr = SetPolicyDescription(endpoint.Id, ref value);
                    if (hr >= 0 && Read(device, endpoint.Id)?.Description != name) return new(Fail, open);
                    return new(hr, open);
                }
                finally { PropVariantClear(ref value); }
            }
            finally { Release(device); }
        }
        finally { Release(enumerator); }
    }

    private static bool IsCurrentEndpoint(IMMDevice device, AudioEndpoint endpoint, out uint state) =>
        device.GetState(out state) >= 0 &&
        (state == (uint)EndpointState.Active || state == (uint)EndpointState.Disabled && SupportsVisibility(endpoint.Key)) &&
        endpoint.Key is { } key && Read(device, endpoint.Id) is { } current && current.Key == key &&
        current.PinPath == endpoint.PinPath && current.InstancePath == endpoint.InstancePath;

    private static bool SupportsVisibility(EndpointKey? key) => key is { IsStreamMix: true } or { VirtualChannel: not null };

    public int SetVisibility(AudioEndpoint endpoint, bool visible)
    {
        if (!SupportsVisibility(endpoint.Key)) return InvalidArgument;
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            int hr = enumerator.GetDevice(endpoint.Id, out var device);
            if (hr < 0) return hr;
            try
            {
                if (!IsCurrentEndpoint(device, endpoint, out uint state)) return NotFound;
                if (state == (uint)(visible ? EndpointState.Active : EndpointState.Disabled)) return 0;
                var client = new PolicyConfigClient();
                try { return ((IAudioPolicyConfig)client).SetEndpointVisibility(endpoint.Id, visible); }
                catch (InvalidCastException) { return unchecked((int)0x80004002); }
                finally { Release(client); }
            }
            finally { Release(device); }
        }
        finally { Release(enumerator); }
    }

    private static int SetPolicyDescription(string id, ref PropVariant value)
    {
        var client = new PolicyConfigClient();
        try { return ((IAudioPolicyConfig)client).SetPropertyValue(id, false, Description, ref value); }
        catch (InvalidCastException) { return unchecked((int)0x80004002); }
        finally { Release(client); }
    }

    private static string ProbePolicyProperty(string id)
    {
        var client = new PolicyConfigClient();
        try
        {
            int hr = ((IAudioPolicyConfig)client).GetPropertyValue(id, false, Description, out var value);
            string? name = hr >= 0 && value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null;
            if (hr >= 0) PropVariantClear(ref value);
            return $"0x{hr:X8} {name}";
        }
        catch (InvalidCastException) { return "0x80004002 (interface unavailable)"; }
        finally { Release(client); }
    }

    public bool PersistDescription(AudioEndpoint endpoint, string name)
    {
        try
        {
            string? path = ProfilePath(endpoint);
            if (path is null) return false;
            using var key = Registry.LocalMachine.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.SetValue);
            if (key is null) return false;
            key.SetValue("DisplayName", name, RegistryValueKind.String);
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or SecurityException or IOException)
        {
            return false;
        }
    }

    private static string? ProfilePath(AudioEndpoint endpoint)
    {
        if (endpoint.Key is not { } key || UsbInstance(endpoint) is not { } usb) return null;
        return $@"SYSTEM\CurrentControlSet\Enum\{usb}\Device Parameters\Config\SoundDeviceProfiles\{key.Folder}\{key.ProfileKey}";
    }

    private static string? UsbInstance(AudioEndpoint endpoint)
    {
        if (endpoint.InstancePath is not { } path) return null;
        string instance = path[(path.IndexOf('.') + 1)..];
        if (CM_Locate_DevNodeW(out uint node, instance, 0) != 0 || CM_Get_Parent(out uint parent, node, 0) != 0)
            return null;
        var id = new StringBuilder(200);
        if (CM_Get_Device_IDW(parent, id, id.Capacity, 0) != 0) return null;
        string usb = id.ToString();
        return usb.StartsWith(@"USB\VID_152A&PID_8756\", StringComparison.OrdinalIgnoreCase) ? usb : null;
    }

    public async Task<EndpointRenameResult> ElevateAsync(EndpointRenameCommand command)
    {
        var start = new ProcessStartInfo
        {
            FileName = Environment.ProcessPath ?? throw new InvalidOperationException("The executable path is unavailable."),
            UseShellExecute = true,
            Verb = "runas"
        };
        start.ArgumentList.Add("--rename-endpoint");
        start.ArgumentList.Add(command.DeviceId);
        start.ArgumentList.Add(command.Name);
        if (command.ProfileKey is not null)
        {
            start.ArgumentList.Add("--sd-key");
            start.ArgumentList.Add(command.ProfileKey);
        }
        try
        {
            using var helper = Process.Start(start);
            if (helper is null) return EndpointRenameResult.Failed;
            await helper.WaitForExitAsync().ConfigureAwait(false);
            return Enum.IsDefined(typeof(EndpointRenameResult), helper.ExitCode)
                ? (EndpointRenameResult)helper.ExitCode : EndpointRenameResult.Failed;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { return EndpointRenameResult.Cancelled; }
        catch (Win32Exception error) when (error.NativeErrorCode == 5) { return EndpointRenameResult.AccessDenied; }
        catch (Win32Exception) { return EndpointRenameResult.Failed; }
    }

    public string Inspect()
    {
        var output = new StringBuilder($"Elevated: {IsElevated}{Environment.NewLine}");
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            foreach (var endpoint in new WindowsAudioEndpointRenamer(this).ReadEndpoints().OrderBy(e => e.Key!.Value.Flow)
                .ThenBy(e => e.Key!.Value.Profile))
            {
                var key = endpoint.Key!.Value;
                Check(enumerator.GetDevice(endpoint.Id, out var device));
                try
                {
                    int ro = device.OpenPropertyStore(ReadOnly, out var readStore);
                    if (ro >= 0) Release(readStore);
                    int rw = device.OpenPropertyStore(ReadWrite, out var writeStore);
                    if (rw >= 0) Release(writeStore);
                    string registry = $@"{AudioRegistry}{key.Flow}\{endpoint.Id[(endpoint.Id.LastIndexOf('.') + 1)..]}\Properties";
                    output.AppendLine($"{key.StorageKey} {endpoint.Id}")
                        .AppendLine($"  DeviceDesc: {endpoint.Description}; FriendlyName: {endpoint.FriendlyName}; Interface: {endpoint.InterfaceName}")
                        .AppendLine($"  Association: {endpoint.Association}; Instance: {endpoint.InstancePath}")
                        .AppendLine($"  Pin: {endpoint.PinPath}")
                        .AppendLine($"  OpenPropertyStore READ: 0x{ro:X8}; READWRITE: 0x{rw:X8}")
                        .AppendLine($"  Audio policy readback: {ProbePolicyProperty(endpoint.Id)}")
                        .AppendLine($"  {key.Flow} Properties: {ProbeRegistry(registry)}")
                        .AppendLine($"  Driver profile: {ProbeRegistry(ProfilePath(endpoint))}");
                }
                finally { Release(device); }
            }
        }
        finally { Release(enumerator); }
        return output.ToString();
    }

    private static string ProbeRegistry(string? path)
    {
        if (path is null) return "path unavailable";
        using var read = Registry.LocalMachine.OpenSubKey(path);
        if (read is null) return "key unavailable";
        var acl = read.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access | AccessControlSections.Owner);
        int status = RegOpenKeyExW(Registry.LocalMachine.Handle, path, 0, (uint)RegistryRights.SetValue, out var setValue);
        setValue?.Dispose();
        return $@"KEY_SET_VALUE {(status == 0 ? "granted" : "unavailable")} (Win32 {status}); {acl}; HKLM\{path}";
    }

    private static string? Get(IPropertyStore store, PropertyKey key)
    {
        if (store.GetValue(key, out var value) < 0) return null;
        try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null; }
        finally { PropVariantClear(ref value); }
    }

    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
    private static void Release(object value) => Marshal.ReleaseComObject(value);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct PropertyKey(string format, uint id)
    {
        private readonly Guid fmtid = new(format);
        private readonly uint pid = id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint Pointer;
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegOpenKeyExW(SafeRegistryHandle key, string path, uint options, uint access, out SafeRegistryHandle result);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")] private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_IDW(uint node, StringBuilder id, int length, uint flags);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(in Guid interfaceId, int classContext, nint parameters, out nint instance);
        [PreserveSig] int OpenPropertyStore(int mode, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(in PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigClient { }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioPolicyConfig
    {
        [PreserveSig] int GetMixFormat();
        [PreserveSig] int GetDeviceFormat();
        [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat();
        [PreserveSig] int GetProcessingPeriod();
        [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode();
        [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.Bool)] bool effects,
            in PropertyKey key, out PropVariant value);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.Bool)] bool effects,
            in PropertyKey key, ref PropVariant value);
        [PreserveSig] int SetDefaultEndpoint();
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.Bool)] bool visible);
    }
}
