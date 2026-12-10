$ErrorActionPreference = 'Stop'
$usb = @(Get-PnpDevice -PresentOnly | Where-Object {
    $_.InstanceId -match '^USB\\VID_152A&PID_8756\\[A-Z0-9&_-]+$' -and $_.FriendlyName -eq 'E2x2 OTG'
})
if ($usb.Count -ne 1 -or $usb[0].Status -ne 'OK') { throw 'Expected one healthy, present E2x2 OTG USB parent.' }
$instanceId = $usb[0].InstanceId
$hklm = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
$instance = 'SYSTEM\CurrentControlSet\Enum\' + $instanceId
$key = $hklm.OpenSubKey($instance)
if ($key.GetValue('Service') -cne 'ToppingProUsbAudio') { throw 'Unexpected USB parent service.' }
if ($key.GetValueNames() -contains 'UpperFilters' -and $key.GetValueKind('UpperFilters') -ne 'MultiString') {
    throw 'The instance UpperFilters value is not REG_MULTI_SZ.'
}
$service = $hklm.OpenSubKey('SYSTEM\CurrentControlSet\Services\ToppingProUsbAudio')
$image = $service.GetValue('ImagePath', '', 'DoNotExpandEnvironmentNames')
if ($image -notmatch '^\\SystemRoot\\System32\\(?:DriverStore\\FileRepository\\[^\\]+\\|drivers\\)ToppingProUsbAudio\.sys$') {
    throw "Unexpected class-driver ImagePath: $image"
}
$image = Join-Path $env:SystemRoot ($image.Substring('\SystemRoot\'.Length))

function Get-RegistryShape([string]$part) {
    $sub = $hklm.OpenSubKey("$instance\Device Parameters\$part")
    if ($null -eq $sub) { return }
    try {
        [pscustomobject]@{ path=$part; valueNames=@($sub.GetValueNames() | Sort-Object) }
        foreach ($child in ($sub.GetSubKeyNames() | Sort-Object)) { Get-RegistryShape "$part\$child" }
    } finally { $sub.Dispose() }
}

$shape = @((Get-RegistryShape 'Config'); (Get-RegistryShape 'Plugin'))
$physical = @{}
foreach ($direction in 'plb', 'rec') {
    $parent = $hklm.OpenSubKey("$instance\Device Parameters\Config\SoundDeviceProfiles\$direction")
    if ($null -eq $parent) { throw "Missing stock profile branch: $direction" }
    try {
        $physical[$direction] = @(foreach ($name in ($parent.GetSubKeyNames() | Sort-Object)) {
            if ($name -notmatch '^sd[1-9][0-9]*$') { throw "Unexpected profile index: $name" }
            $profile = $parent.OpenSubKey($name)
            try {
                $locations = @(foreach ($loc in ($profile.GetSubKeyNames() | Sort-Object)) {
                    $channel = $profile.OpenSubKey($loc)
                    try {
                        if ($loc -notmatch '^Loc_[0-9]+$' -or $null -eq $channel.GetValue('ChannelIndex') -or
                            $channel.GetValueKind('ChannelIndex') -ne 'DWord') { throw "Invalid profile mapping: $name\$loc" }
                        [pscustomobject]@{ index=[int]$channel.GetValue('ChannelIndex'); virtual=($channel.GetValue('Virtual', 0) -ne 0) }
                    } finally { $channel.Dispose() }
                })
                [pscustomobject]@{ key=$name; name=$profile.GetValue('DisplayName'); locations=$locations }
            } finally { $profile.Dispose() }
        })
    } finally { $parent.Dispose() }
}
$endpoints = @(Get-PnpDevice -Class AudioEndpoint -PresentOnly | Where-Object {
    $_.Status -eq 'OK' -and $_.FriendlyName -match 'E2x2 OTG'
} | Sort-Object InstanceId | ForEach-Object {
    $side = if ($_.InstanceId -match '^SWD\\MMDEVAPI\\\{0\.0\.0\.') { 'playback' }
        elseif ($_.InstanceId -match '^SWD\\MMDEVAPI\\\{0\.0\.1\.') { 'recording' }
        else { throw "Unrecognized endpoint direction: $($_.InstanceId)" }
    [pscustomobject]@{ side=$side; name=$_.FriendlyName; instanceId=$_.InstanceId }
})
$media = $hklm.OpenSubKey('SYSTEM\CurrentControlSet\Control\MediaCategories')
[pscustomobject]@{
    computer=$env:COMPUTERNAME; instanceId=$instanceId; service=$key.GetValue('Service')
    driverPath=$image; driverFileVersion=(Get-Item -LiteralPath $image).VersionInfo.FileVersion
    driverSha256=(Get-FileHash -LiteralPath $image -Algorithm SHA256).Hash
    upperFilters=@($key.GetValue('UpperFilters', [string[]]@()))
    shape=$shape; physical=$physical; endpoints=$endpoints
    mediaCategoryKeys=@(if ($null -ne $media) { $media.GetSubKeyNames() | Sort-Object })
} | ConvertTo-Json -Depth 10 -Compress
