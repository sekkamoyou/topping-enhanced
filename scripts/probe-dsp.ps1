#Requires -Version 5.1
[CmdletBinding()]
param([switch]$Weights)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (-not [Environment]::Is64BitProcess) { throw 'Use 64-bit Windows PowerShell.' }
$state = & (Join-Path $PSScriptRoot 'read-state.ps1') | ConvertFrom-Json
$dll = 'C:\Program Files\TOPPING Pro\USB Audio Device Driver\x64\ToppingProUsbAudioapi_x64.dll'
if ($state.driverSha256 -ne '52F77ABAA22F35AC7C66500A689CCA3B1C9486DBECABBD26CF1B22226F72CA16' -or
    (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne 'EFBEE7F3984829C7BD2A0550F954BF929D381675CF712F925BB8B239A5679DE2') {
    throw 'The installed TOPPING driver or API DLL differs from the audited probe ABI.'
}

if (-not ('ToppingEnhanced.Probe' -as [type])) {
    Add-Type -Language CSharp -TypeDefinition @"
using System.Runtime.InteropServices;

namespace ToppingEnhanced {
    public static class Probe {
        private const string Dll = @"C:\Program Files\TOPPING Pro\USB Audio Device Driver\x64\ToppingProUsbAudioapi_x64.dll";

        [DllImport(Dll, ExactSpelling = true)]
        public static extern uint TUSBAUDIO_EnumerateDevices();

        [DllImport(Dll, ExactSpelling = true)]
        public static extern uint TUSBAUDIO_GetDeviceCount();

        [DllImport(Dll, ExactSpelling = true)]
        public static extern uint TUSBAUDIO_OpenDeviceByIndex(uint index, out uint handle);

        [DllImport(Dll, ExactSpelling = true)]
        public static extern uint TUSBAUDIO_GetDeviceInstanceIdString(uint handle, [Out] byte[] buffer, uint characters);

        [DllImport(Dll, ExactSpelling = true)]
        public static extern uint TUSBAUDIO_GetDspProperty(uint handle, [In, Out] byte[] buffer, uint byteCount);

        [DllImport(Dll, ExactSpelling = true)]
        public static extern uint TUSBAUDIO_CloseDevice(uint handle);
    }
}
"@
}

function Get-PropertyBuffer([uint32]$Property, [int]$Length) {
    $bytes = New-Object byte[] $Length
    [BitConverter]::GetBytes([uint32]0x4D).CopyTo($bytes, 0)
    [BitConverter]::GetBytes($Property).CopyTo($bytes, 4)
    return ,$bytes
}

function Read-Dsp([uint32]$Handle) {
    $buf = Get-PropertyBuffer 42 16
    $status = [ToppingEnhanced.Probe]::TUSBAUDIO_GetDspProperty($Handle, $buf, $buf.Length)
    if ($status -ne 0) {
        $mode = if ($state.upperFilters -contains 'tusbaudiodsp_mixer') { 'mixer query failed' } else { 'stock mode, mixer unavailable' }
        Write-Output ("Property 42: status 0x{0:X8} ({1})" -f $status, $mode)
        return
    }
    $version = [BitConverter]::ToUInt64($buf, 8)
    Write-Output ("Property 42: mixer protocol {0} (expected 2)" -f $version)
    if ($version -ne 2) { throw "Unexpected mixer protocol $version." }

    $names = 'DevOut','DevIn','AppIn','AppOut','VirtIn','VirtOut'
    $counts = @{}
    for ($i=0; $i -lt $names.Length; $i++) {
        $id = [uint32](100 + $i)
        $buf = Get-PropertyBuffer $id 12
        $status = [ToppingEnhanced.Probe]::TUSBAUDIO_GetDspProperty($Handle, $buf, $buf.Length)
        if ($status -ne 0) { Write-Output ("Property {0} ({1}): status 0x{2:X8}" -f $id, $names[$i], $status); continue }
        $counts[$names[$i]] = [BitConverter]::ToUInt32($buf, 8)
        Write-Output ("Property {0} ({1}): {2}" -f $id, $names[$i], $counts[$names[$i]])
    }
    if (-not $Weights -or -not $counts.ContainsKey('VirtIn') -or
        -not $counts.ContainsKey('VirtOut') -or -not $counts.ContainsKey('DevOut')) { return }
    if ($counts.VirtIn -gt 128 -or $counts.VirtOut -gt 128) { throw 'Virtual channel counts exceed the probe limit.' }

    $rows = @(foreach ($group in 1, 2) {
        $limit = if ($group -eq 1) { [Math]::Min(2, [int]$counts.DevOut) } else { $counts.VirtOut }
        for ($inputChannel=0; $inputChannel -lt $counts.VirtIn; $inputChannel++) {
            for ($outputChannel=0; $outputChannel -lt $limit; $outputChannel++) {
                [pscustomobject]@{ In=$inputChannel; Out=$outputChannel; Group=$group }
            }
        }
    })
    if ($rows.Count -eq 0) { return }
    $buf = Get-PropertyBuffer 200 (8 + $rows.Count*8)
    for ($i=0; $i -lt $rows.Count; $i++) {
        $offset = 8 + $i*8
        $buf[$offset] = 2
        $buf[$offset+1] = $rows[$i].In
        $buf[$offset+2] = $rows[$i].Group
        $buf[$offset+3] = $rows[$i].Out
    }
    $status = [ToppingEnhanced.Probe]::TUSBAUDIO_GetDspProperty($Handle, $buf, $buf.Length)
    if ($status -ne 0) { Write-Output ('Property 200: status 0x{0:X8}' -f $status); return }
    for ($i=0; $i -lt $rows.Count; $i++) {
        $gain = [BitConverter]::ToUInt32($buf, 12 + $i*8)
        if ($gain -eq 0) { continue }
        $dest = if ($rows[$i].Group -eq 1) { 'DevOut' } else { 'VirtOut' }
        Write-Output ('VirtIn{0} -> {1}{2}: 0x{3:X8}' -f $rows[$i].In, $dest, $rows[$i].Out, $gain)
    }
}

$status = [ToppingEnhanced.Probe]::TUSBAUDIO_EnumerateDevices()
if ($status -ne 0) { throw ('EnumerateDevices returned 0x{0:X8}' -f $status) }
$count = [ToppingEnhanced.Probe]::TUSBAUDIO_GetDeviceCount()
for ($index=0; $index -lt $count; $index++) {
    [uint32]$handle = 0
    $status = [ToppingEnhanced.Probe]::TUSBAUDIO_OpenDeviceByIndex($index, [ref]$handle)
    if ($status -ne 0 -or $handle -eq 0) {
        Write-Verbose ('Open index {0}: status 0x{1:X8}' -f $index, $status)
        continue
    }
    try {
        $idBuffer = New-Object byte[] 2048
        $status = [ToppingEnhanced.Probe]::TUSBAUDIO_GetDeviceInstanceIdString($handle, $idBuffer, 1024)
        if ($status -ne 0) { continue }
        $id = [Text.Encoding]::Unicode.GetString($idBuffer).Split([char]0)[0]
        if ($id -ne $state.instanceId) { continue }
        Write-Output "E2x2 OTG $id (API index $index)"
        Read-Dsp $handle
        return
    } finally {
        $status = [ToppingEnhanced.Probe]::TUSBAUDIO_CloseDevice($handle)
        if ($status -ne 0) { Write-Warning ('CloseDevice returned 0x{0:X8}' -f $status) }
    }
}
throw 'The TOPPING API could not open and identify the exact E2x2 OTG instance.'
