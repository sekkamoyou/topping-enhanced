# Shared Windows PowerShell 5.1 helpers for setup and rollback.
param([string]$PreferredLanguage, [ValidateRange(1,12)][int]$VirtualPairs = 12, [switch]$Embedded)

if (-not $Embedded) { . (Join-Path $PSScriptRoot 'setup-strings.ps1') }
$SetupLanguage = Resolve-SetupLanguage $PreferredLanguage
$ErrorActionPreference = 'Stop'
$ProjectRoot = if ($Embedded) { [AppContext]::BaseDirectory } else { Split-Path -Parent $PSScriptRoot }
$InstallRoot = Join-Path $env:LOCALAPPDATA 'ToppingEnhanced'
$Backups = Join-Path $InstallRoot 'backups'
$FilterName = 'tusbaudiodsp_mixer'
$DriverImagePath = 'System32\drivers\tusbaudiodsp_mixer.sys'
$DriverFile = Join-Path $env:SystemRoot $DriverImagePath
$ServiceKey = "HKLM:\SYSTEM\CurrentControlSet\Services\$FilterName"
$UsbPattern = '^USB\\VID_152A&PID_8756\\[A-Z0-9&_-]+$'
$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$ShortcutName = 'TOPPING Enhanced Mixer.lnk'
$InstalledScripts = 'setup.ps1', 'uninstall.ps1', 'deployment.ps1', 'rollback.ps1', 'setup-strings.ps1'
$PowerShellExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$RuntimeUrl = 'https://dotnet.microsoft.com/en-us/download/dotnet/9.0'
$MediaRoot = 'SYSTEM\CurrentControlSet\Control\MediaCategories'

function Test-Admin {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $principal = [Security.Principal.WindowsPrincipal]::new($identity)
        return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    } finally { $identity.Dispose() }
}

function Assert-Admin {
    if (-not [Environment]::Is64BitProcess -or -not (Test-Admin)) {
        throw (Get-SetupText Admin64)
    }
}

function Invoke-ElevatedScript([string]$Script, [string[]]$Arguments) {
    $command = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $Script + '"'))
    $command += $Arguments | ForEach-Object { '"' + $_ + '"' }
    $process = Start-Process -FilePath $PowerShellExe -Verb RunAs -ArgumentList $command -PassThru
    try {
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw (Get-SetupText AdminFailed @($process.ExitCode)) }
    } finally { $process.Dispose() }
}

function Invoke-NativeChecked([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw (Get-SetupText ProgramFailed @($Program; $LASTEXITCODE)) }
}

function Confirm-Choice([string]$Question) {
    return (Read-Host (Get-SetupText ChoicePrompt @($Question))) -match (Get-SetupText YesPattern)
}

function Test-DesktopRuntime {
    $programs = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
    $dotnet = Join-Path $programs 'dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $dotnet -PathType Leaf) {
        $runtimes = & $dotnet --list-runtimes
        if ($LASTEXITCODE -eq 0 -and ($runtimes -match '^Microsoft\.WindowsDesktop\.App 9\.')) { return $true }
    }
    $shared = Join-Path $programs 'dotnet\shared\Microsoft.WindowsDesktop.App'
    return @(Get-ChildItem -LiteralPath $shared -Filter '9.*' -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'Microsoft.WindowsDesktop.App.deps.json') }).Count -gt 0
}

function Get-InstanceKey([string]$InstanceId) {
    if ($InstanceId -notmatch $UsbPattern) { throw (Get-SetupText InvalidUsbId) }
    return "HKLM:\SYSTEM\CurrentControlSet\Enum\$InstanceId"
}

function Get-E2x2Device {
    $devices = @(Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -match $UsbPattern })
    if ($devices.Count -gt 1) { throw (Get-SetupText OneDeviceOnly) }
    if ($devices.Count -eq 1) { return $devices[0] }
}

function Get-Filters([string]$Path) {
    $key = Get-Item -LiteralPath $Path
    try {
        if ($key.GetValueNames() -contains 'UpperFilters') {
            if ($key.GetValueKind('UpperFilters') -ne 'MultiString') { throw (Get-SetupText InvalidFilters) }
            $key.GetValue('UpperFilters')
        }
    } finally { $key.Dispose() }
}

function Get-BinaryVersion([string]$Path) {
    $v = (Get-Item -LiteralPath $Path).VersionInfo
    return '{0}.{1}.{2}.{3}' -f $v.FileMajorPart, $v.FileMinorPart, $v.FileBuildPart, $v.FilePrivatePart
}

function Get-ToppingDriver($Device) {
    if ($null -eq $Device -or $Device.Status -ne 'OK') { throw (Get-SetupText WorkingDevice) }
    $path = Get-InstanceKey $Device.InstanceId
    if ((Get-ItemProperty -LiteralPath $path -Name Service).Service -ne 'ToppingProUsbAudio') {
        throw (Get-SetupText StockDriverRequired)
    }
    $image = (Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\ToppingProUsbAudio' -Name ImagePath).ImagePath
    if ($image -notmatch '^\\SystemRoot\\(System32\\(?:DriverStore\\FileRepository\\[^\\]+\\|drivers\\)ToppingProUsbAudio\.sys)$') {
        throw (Get-SetupText DriverLocationUnknown @($image))
    }
    $binary = Join-Path $env:SystemRoot $Matches[1]
    return [pscustomobject]@{ Path=$binary; Version=(Get-BinaryVersion $binary) }
}

function Get-E2x2EndpointCounts {
    # Read the PnP parent so user-edited Windows sound-device names do not affect detection.
    $count = @{ Playback=0; Recording=0 }
    foreach ($endpoint in (Get-PnpDevice -Class AudioEndpoint -PresentOnly -ErrorAction SilentlyContinue)) {
        if ($endpoint.Status -ne 'OK' -or $endpoint.InstanceId -notmatch '^SWD\\MMDEVAPI\\\{0\.0\.([01])\.') { continue }
        $side = if ($Matches[1] -eq '0') { 'Playback' } else { 'Recording' }
        $parent = Get-PnpDeviceProperty -InstanceId $endpoint.InstanceId -KeyName DEVPKEY_Device_Parent -ErrorAction SilentlyContinue
        if ($parent.InstanceId -eq $endpoint.InstanceId -and $parent.Data -like 'TUSBAUDIO_ENUM\VID_152A&PID_8756&KS\*') { $count[$side]++ }
    }
    return $count
}

function Get-SetupStatus {
    $device = Get-E2x2Device
    $driver = $null
    $diagnostic = $null
    if ($device -and $device.Status -eq 'OK') {
        try { $driver = Get-ToppingDriver $device }
        catch { $diagnostic = $_.Exception.Message }
    }
    $service = Get-Service -Name $FilterName -ErrorAction SilentlyContinue
    $endpoints = if ($device) { Get-E2x2EndpointCounts } else { @{ Playback=0; Recording=0 } }
    $pairs = if ($endpoints.Playback - 4 -eq $endpoints.Recording - 5) { $endpoints.Playback - 4 } else { 0 }
    return [pscustomobject]@{
        Device=$device; Driver=$driver; Endpoints=$endpoints; Diagnostic=$diagnostic
        VirtualPairs=$pairs
        Ready=($null -ne $driver -and $service.Status -eq 'Running' -and $pairs -ge 1 -and $pairs -le 12)
    }
}

function Read-DriverPath([string]$Version) {
    Write-Host (Get-SetupText DriverFilePrompt @($Version))
    $picker = $null
    try {
        Add-Type -AssemblyName System.Windows.Forms
        $picker = [Windows.Forms.OpenFileDialog]::new()
        $picker.Title = (Get-SetupText DriverPickerTitle @($Version))
        $picker.Filter = Get-SetupText DriverPickerFilter
        $picker.CheckFileExists = $true
        if ($picker.ShowDialog() -eq [Windows.Forms.DialogResult]::OK) { return $picker.FileName }
        return
    } catch {
        return (Read-Host (Get-SetupText DriverPathPrompt)).Trim().Trim('"')
    } finally { if ($picker) { $picker.Dispose() } }
}

function Assert-MixerBinary([string]$Path, [string]$Version) {
    if ([IO.Path]::GetExtension($Path) -ne '.sys') { throw (Get-SetupText SysExtension) }
    $actual = Get-BinaryVersion $Path
    if ($actual -ne $Version) { throw (Get-SetupText VersionMismatch @($actual; $Version)) }
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        if ($reader.ReadUInt16() -ne 0x5a4d) { throw (Get-SetupText InvalidDriverImage) }
        $reader.BaseStream.Position = 0x3c
        $reader.BaseStream.Position = $reader.ReadUInt32()
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) {
            throw (Get-SetupText X64Required)
        }
    } finally { $reader.Dispose() }
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '^CN=Microsoft Windows Hardware Compatibility Publisher(?:,|$)') {
        throw (Get-SetupText WhqlRequired @($signature.Status))
    }
    if ((Get-Item -LiteralPath $Path).VersionInfo.OriginalFilename -ne "$FilterName.sys") {
        throw (Get-SetupText DriverNameMismatch @($FilterName))
    }
}

function Resolve-MixerBinary([string]$Path, [string]$Version, [string]$Extraction) {
    $source = (Resolve-Path -LiteralPath $Path).ProviderPath
    switch ([IO.Path]::GetExtension($source)) {
        '.sys' {
            Assert-MixerBinary $source $Version
            return $source
        }
        '.msi' {
            $signature = Get-AuthenticodeSignature -LiteralPath $source
            if ($signature.Status -ne 'Valid') { throw (Get-SetupText MsiSignatureStatus @($signature.Status)) }
            [IO.Directory]::CreateDirectory($Extraction) | Out-Null
            $args = '/a "' + $source + '" /qn TARGETDIR="' + $Extraction + '"'
            $msi = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\msiexec.exe') -ArgumentList $args -PassThru
            try {
                $msi.WaitForExit()
                if ($msi.ExitCode -ne 0) { throw (Get-SetupText MsiExtractFailed @($msi.ExitCode)) }
            } finally { $msi.Dispose() }
            $files = @(Get-ChildItem -LiteralPath $Extraction -Recurse -File -Filter '*_mixer.sys')
            if (-not $files.Count) { throw (Get-SetupText MixerMissingFromMsi) }
            $matching = @($files | Where-Object { (Get-BinaryVersion $_.FullName) -eq $Version })
            if (-not $matching.Count) {
                $versions = ($files | ForEach-Object { Get-BinaryVersion $_.FullName } | Sort-Object -Unique) -join ', '
                throw (Get-SetupText MsiVersionMismatch @($versions; $Version))
            }
            $distinct = @($matching | ForEach-Object { Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256 } | Group-Object Hash)
            if ($distinct.Count -ne 1) { throw (Get-SetupText MultipleMixers) }
            $binary = $matching[0].FullName
            Assert-MixerBinary $binary $Version
            return $binary
        }
        default { throw (Get-SetupText SelectDriverFile) }
    }
}

function Wait-E2x2Endpoints([int]$Playback, [int]$Recording) {
    $deadline = [DateTime]::UtcNow.AddSeconds(40)
    do {
        $counts = Get-E2x2EndpointCounts
        if ($counts.Playback -eq $Playback -and $counts.Recording -eq $Recording) { return }
        Start-Sleep -Seconds 2
    } while ([DateTime]::UtcNow -lt $deadline)
    throw (Get-SetupText EndpointCheckFailed @($counts.Playback; $Playback; $counts.Recording; $Recording))
}

function Restart-E2x2([string]$InstanceId) {
    $null = Get-InstanceKey $InstanceId
    & pnputil.exe /restart-device $InstanceId | Out-Host
    $code = $LASTEXITCODE
    if ($code -eq 0) { return }
    if ($code -ne 3010) { throw (Get-SetupText PnpRestartFailed @($code)) }
    Write-Host (Get-SetupText ReconnectSamePort)
    $deadline = [DateTime]::UtcNow.AddMinutes(3)
    $removed = $false
    do {
        $device = Get-E2x2Device
        if (-not $device -or $device.InstanceId -ne $InstanceId -or $device.Status -ne 'OK') { $removed = $true }
        elseif ($removed) { return }
        Start-Sleep -Milliseconds 750
    } while ([DateTime]::UtcNow -lt $deadline)
    throw (Get-SetupText ReconnectTimeout)
}

function Enter-DeploymentLock {
    $mutex = [Threading.Mutex]::new($false, 'Global\ToppingEnhancedE2x2OTG')
    try {
        try { $owned = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
        if (-not $owned) { throw (Get-SetupText DeploymentBusy) }
        return $mutex
    } catch { $mutex.Dispose(); throw }
}

function Save-Receipt([string]$Path, $Receipt) {
    $temporary = $Path + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllText($temporary, ($Receipt | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
        if ([IO.File]::Exists($Path)) { [IO.File]::Replace($temporary, $Path, [NullString]::Value) }
        else { [IO.File]::Move($temporary, $Path) }
    } finally { if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) } }
}

function Get-MediaId([string]$Side, [int]$Pair) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $bytes = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes("topping-enhanced/e2x2-otg/$Side/$Pair")) }
    finally { $sha.Dispose() }
    $bytes[6] = ($bytes[6] -band 15) -bor 128
    $bytes[8] = ($bytes[8] -band 63) -bor 128
    $hex = [BitConverter]::ToString($bytes, 0, 16).Replace('-', '').ToLowerInvariant()
    return ([Guid]::ParseExact($hex, 'N')).ToString('B')
}

function Add-PlannedValue($Plan, [string]$Key, [string]$Name, [string]$Kind, $Value) {
    $registryPath = 'HKLM:\' + $Key
    if ($Plan.CheckConflicts -and (Test-Path -LiteralPath $registryPath)) {
        $item = Get-Item -LiteralPath $registryPath
        try {
            if ($item.GetValueNames() -contains $Name) { throw (Get-SetupText ConflictingKey @($Key)) }
        } finally { $item.Dispose() }
    }
    $Plan.Values.Add([pscustomobject]@{ Key=$Key; Name=$Name; Kind=$Kind; Value=$Value })
}

function Add-PlannedTree($Plan, [string]$Key) {
    if ($Plan.CheckConflicts -and (Test-Path -LiteralPath ('HKLM:\' + $Key))) { throw (Get-SetupText ConflictingKey @($Key)) }
    $Plan.Trees.Add($Key)
}

function New-ChannelPlan([string]$InstanceId, [ValidateRange(1,12)][int]$Pairs = $VirtualPairs) {
    $null = Get-InstanceKey $InstanceId
    $parameters = "SYSTEM\CurrentControlSet\Enum\$InstanceId\Device Parameters"
    $config = "$parameters\Config"
    $virtual = "$config\VirtualChannelProfiles"
    $sound = "$config\SoundDeviceProfiles"
    $plugin = "$parameters\Plugin"
    $plan = [pscustomobject]@{
        Values=[Collections.Generic.List[object]]::new()
        Trees=[Collections.Generic.List[string]]::new()
        CheckConflicts=$true
    }

    if (-not (Test-Path -LiteralPath "HKLM:\$sound")) { throw (Get-SetupText StockProfilesMissing) }
    Add-PlannedValue $plan $config EnablePlugin DWord 1
    foreach ($key in $virtual, $plugin) {
        if (-not (Test-Path -LiteralPath "HKLM:\$key")) { Add-PlannedTree $plan $key }
    }
    foreach ($side in 'plb','rec') {
        $direction, $stock, $branch = if ($side -eq 'plb') { 'Out', 4, 'out' } else { 'In', 5, 'in' }
        $physical = @(Get-ChildItem -LiteralPath "HKLM:\$sound\$side")
        if ($physical.Count -ne $stock) { throw (Get-SetupText StockProfileCount @((Format-SetupDirection $Side); $stock)) }
        for ($i=1; $i -le $stock; $i++) {
            for ($channel=0; $channel -lt 2; $channel++) {
                $location = Get-ItemProperty -LiteralPath "HKLM:\$sound\$side\sd$i\Loc_0$channel"
                if ($location.Virtual -or $location.ChannelIndex -ne (($i-1)*2 + $channel)) {
                    throw (Get-SetupText ProfileMappingInvalid @((Format-SetupDirection $Side)))
                }
            }
        }
        $profile = "te_e2x2_vc_$branch"
        $profileKey = "$virtual\$profile"
        Add-PlannedTree $plan $profileKey
        $formats = @(Get-ChildItem -LiteralPath "HKLM:\$config" | Where-Object { $_.PSChildName -match "^StreamFormat$($direction)_[0-9]+$" })
        if (-not $formats.Count) { throw (Get-SetupText StreamFormatsMissing @((Format-SetupDirection $direction))) }
        foreach ($format in $formats) {
            Add-PlannedValue $plan "$config\$($format.PSChildName)" DefaultVirtualChannelProfile String $profile
        }
    }
    $channels = New-VirtualProfilePlan $InstanceId $Pairs
    foreach ($tree in $channels.Trees) { Add-PlannedTree $plan $tree }
    foreach ($entry in $channels.Values) { Add-PlannedValue $plan $entry.Key $entry.Name $entry.Kind $entry.Value }
    return $plan
}

# Pure schema used by both initial provisioning and in-place resizing.
function New-VirtualProfilePlan([string]$InstanceId, [ValidateRange(1,12)][int]$Pairs = $VirtualPairs) {
    $null = Get-InstanceKey $InstanceId
    $parameters = "SYSTEM\CurrentControlSet\Enum\$InstanceId\Device Parameters"
    $plugin = "$parameters\Plugin"
    $sound = "$parameters\Config\SoundDeviceProfiles"
    $pinCategory = '{DFF21FE3-F70F-11D0-B917-00A0C9223196}'
    $plan = [pscustomobject]@{
        Values=[Collections.Generic.List[object]]::new()
        Trees=[Collections.Generic.List[string]]::new()
        CheckConflicts=$false
    }

    foreach ($side in 'plb','rec') {
        $direction, $stock = if ($side -eq 'plb') { 'Out', 4 } else { 'In', 5 }
        $profileKey = "$parameters\Config\VirtualChannelProfiles\te_e2x2_vc_$($direction.ToLowerInvariant())"
        for ($pair=0; $pair -lt $Pairs; $pair++) {
            $first = 2 * $pair
            $name = "Virt $direction $($first+1)/$($first+2)"
            $device = "$sound\$side\sd$($stock+$pair+1)"
            $id = Get-MediaId $side $pair
            $category = "$MediaRoot\$id"
            Add-PlannedTree $plan $device
            Add-PlannedTree $plan $category
            Add-PlannedValue $plan $category Name String $name
            Add-PlannedValue $plan $category Display Binary ([byte[]](0,0,0,0))
            Add-PlannedValue $plan $device DisplayName String $name
            Add-PlannedValue $plan $device PinCategoryGuid String $pinCategory
            Add-PlannedValue $plan $device PinNameGuid String $id
            Add-PlannedValue $plan $device Type DWord 0

            for ($channel=0; $channel -lt 2; $channel++) {
                $index = $first + $channel
                $letter = @('L', 'R')[$channel]
                $vchan = "$profileKey\Vchan_$($index.ToString('00'))"
                Add-PlannedTree $plan $vchan
                $location = "$device\Loc_0$channel"
                Add-PlannedValue $plan $vchan ChannelName String "$name $letter"
                Add-PlannedValue $plan $vchan ExposeToAsio DWord 1
                Add-PlannedValue $plan $vchan Hidden DWord 0
                Add-PlannedValue $plan $location ChannelIndex DWord $index
                Add-PlannedValue $plan $location Virtual DWord 1
            }
        }
    }

    foreach ($name in 'WeightRegistryFormat','Process_VirtIn_DevOut','Process_VirtIn_VirtOut') {
        Add-PlannedValue $plan $plugin $name Binary ([BitConverter]::GetBytes([uint32]1))
    }
    $unity = [uint32]0x01000000
    for ($input=0; $input -lt 2*$Pairs; $input++) {
        foreach ($group in 'VirtOut', 'DevOut') {
            $outputs = if ($group -eq 'VirtOut') { 2*$Pairs } else { 8 }
            for ($output=0; $output -lt $outputs; $output++) {
                # Set even the direct-loopback diagonal to zero so it starts off.
                $weight = if ($group -eq 'DevOut' -and ($input % 2) -eq $output) { $unity }
                    else { [uint32]0 }
                Add-PlannedValue $plan $plugin "w_VirtIn$($input)_$group$output" Binary ([BitConverter]::GetBytes($weight))
            }
        }
    }
    return $plan
}

function Write-Plan($Plan) {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
    try {
        foreach ($entry in $Plan.Values) {
            $key = $base.CreateSubKey($entry.Key)
            try { $key.SetValue($entry.Name, $entry.Value, $entry.Kind) }
            finally { $key.Dispose() }
        }
    } finally { $base.Dispose() }
}

function Save-RollbackPlan([string]$Path, $Plan) {
    $lines = @('Windows Registry Editor Version 5.00', '')
    foreach ($group in ($Plan.Values | Group-Object -Property Key)) {
        $key = $group.Name
        if (@($Plan.Trees | Where-Object { $key -eq $_ -or $key.StartsWith($_ + '\') }).Count) { continue }
        $lines += "[HKEY_LOCAL_MACHINE\$key]"
        $lines += $group.Group | ForEach-Object { '"' + $_.Name + '"=-' }
        $lines += ''
    }
    foreach ($key in ($Plan.Trees | Sort-Object Length)) {
        if (@($Plan.Trees | Where-Object { $key.StartsWith($_ + '\') }).Count) { continue }
        $lines += "[-HKEY_LOCAL_MACHINE\$key]"
        $lines += ''
    }
    [IO.File]::WriteAllLines($Path, [string[]]$lines, [Text.Encoding]::Unicode)
}

function Invoke-MixerDeploy([string]$Source, [string]$BackupRoot, [switch]$Reinstall, [string]$LegacyBackupRoot,
    [ValidateRange(1,12)][int]$Pairs = $VirtualPairs) {
    Assert-Admin
    $lock = Enter-DeploymentLock
    $staged = $null
    $receiptPath = $null
    try {
        $device = Get-E2x2Device
        $driver = Get-ToppingDriver $device
        $hash = (Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash
        Assert-MixerBinary $Source $driver.Version
        if ((Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash -cne $hash) {
            throw (Get-SetupText DriverChangedDuringCheck)
        }
        $activeRoot = Get-ActiveBackupRoot $BackupRoot $LegacyBackupRoot
        if ($Reinstall -and $activeRoot) { Invoke-MixerRollback $activeRoot }
        elseif ($activeRoot) { throw (Get-SetupText ExistingReceipt) }

        $instance = Get-InstanceKey $device.InstanceId
        if ((Test-Path -LiteralPath $DriverFile) -or (Test-Path -LiteralPath $ServiceKey) -or
            (@(Get-Filters $instance) -contains $FilterName)) {
            throw (Get-SetupText ExistingMixer)
        }
        $plan = New-ChannelPlan $device.InstanceId $Pairs
        $counts = Get-E2x2EndpointCounts
        if ($counts.Playback -ne 4 -or $counts.Recording -ne 5) { throw (Get-SetupText StockEndpointCountsMissing) }

        $stamp = (Get-Date).ToString('yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
        $backup = Join-Path $BackupRoot $stamp
        [IO.Directory]::CreateDirectory($backup) | Out-Null
        $receiptPath = Join-Path $BackupRoot 'active.json'
        $rollback = Join-Path $backup 'rollback.reg'
        Invoke-NativeChecked reg.exe @('export', "HKLM\SYSTEM\CurrentControlSet\Enum\$($device.InstanceId)", (Join-Path $backup 'e2x2-enum.reg'))
        Save-RollbackPlan $rollback $plan

        $staged = Join-Path (Split-Path -Parent $DriverFile) ("ToppingEnhanced-$stamp.tmp")
        Copy-Item -LiteralPath $Source -Destination $staged
        if ((Get-FileHash -LiteralPath $staged -Algorithm SHA256).Hash -cne $hash) { throw (Get-SetupText DriverChangedAfterCheck) }
        $receipt = [pscustomobject]@{
            computer=$env:COMPUTERNAME; instanceId=$device.InstanceId; backup=$stamp
            mixerHash=$hash; rollbackHash=(Get-FileHash -LiteralPath $rollback -Algorithm SHA256).Hash
            playback=$counts.Playback; recording=$counts.Recording; virtualPairs=$Pairs
            fileRequested=$true; serviceRequested=$false; filterRequested=$false; registryRequested=$false
        }
        Save-Receipt $receiptPath $receipt
        [IO.File]::Move($staged, $DriverFile)
        $receipt.serviceRequested = $true
        Save-Receipt $receiptPath $receipt
        Invoke-NativeChecked sc.exe @('create', $FilterName, 'type=', 'kernel', 'start=', 'demand', 'binPath=', $DriverImagePath)

        $filters = @(Get-Filters $instance)
        if ($filters -contains $FilterName) { throw (Get-SetupText FilterAlreadyRegistered) }
        $receipt.filterRequested = $true
        Save-Receipt $receiptPath $receipt
        New-ItemProperty -LiteralPath $instance -Name UpperFilters -PropertyType MultiString -Value ([string[]]($filters + $FilterName)) -Force | Out-Null

        $receipt.registryRequested = $true
        Save-Receipt $receiptPath $receipt
        Write-Plan $plan
        Restart-E2x2 $device.InstanceId
        Wait-E2x2Endpoints (4 + $Pairs) (5 + $Pairs)
        if ((Get-Service -Name $FilterName).Status -ne 'Running') { throw (Get-SetupText MixerServiceNotRunning) }
        Write-Host (Get-SetupText MixerVerified @($Pairs))
    } catch {
        if ($receiptPath -and (Test-Path -LiteralPath $receiptPath)) {
            Write-Warning (Get-SetupText RollbackSaved)
        }
        throw
    } finally {
        if ($staged -and (Test-Path -LiteralPath $staged)) { Remove-Item -LiteralPath $staged }
        $lock.ReleaseMutex()
        $lock.Dispose()
    }
}

function Get-ActiveBackupRoot([string]$Primary, [string]$Legacy) {
    foreach ($folder in $Primary, $Legacy) {
        if ($folder -and (Test-Path -LiteralPath (Join-Path $folder 'active.json') -PathType Leaf)) { return $folder }
    }
}

function Get-RollbackPath([string]$Backup, $Receipt) {
    $name = if ($Receipt.rollbackFile) { $Receipt.rollbackFile } else { 'rollback.reg' }
    if ($name -notmatch '^rollback(?:-[a-f0-9]{32})?\.reg$') { throw (Get-SetupText InvalidBackupPath) }
    Join-Path $Backup $name
}

function Compare-VirtualProfilePlan($Before, $After) {
    $trees = @($After.Trees | Where-Object { $_ -notin $Before.Trees })
    $oldValues = @{}
    foreach ($entry in $Before.Values) { $oldValues["$($entry.Key)|$($entry.Name)"] = $true }
    [pscustomobject]@{
        Trees=$trees
        Values=@($After.Values | Where-Object { -not $oldValues.ContainsKey("$($_.Key)|$($_.Name)") })
    }
}

function Read-ResizeTree($Registry, [string]$Path) {
    $key = $Registry.OpenSubKey($Path)
    if (-not $key) { return }
    try {
        foreach ($name in $key.GetValueNames()) {
            [pscustomobject]@{ Key=$Path; Name=$name; Kind=$key.GetValueKind($name)
                Value=$key.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
        }
        foreach ($child in $key.GetSubKeyNames()) { Read-ResizeTree $Registry "$Path\$child" }
    } finally { $key.Dispose() }
}

function Remove-VirtualPlan($Registry, $Plan) {
    foreach ($entry in $Plan.Values) {
        $key = $Registry.OpenSubKey($entry.Key, $true)
        if ($key) { try { $key.DeleteValue($entry.Name, $false) } finally { $key.Dispose() } }
    }
    foreach ($tree in $Plan.Trees) { $Registry.DeleteSubKeyTree($tree, $false) }
}

function Invoke-VirtualResizeRestart([string]$InstanceId) {
    $null = Get-InstanceKey $InstanceId
    # The device ID has already been checked against a strict character allowlist.
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = Join-Path ([Environment]::SystemDirectory) 'pnputil.exe'
    $start.Arguments = '/restart-device "' + $InstanceId + '"'
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($start)
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        ConvertFrom-VirtualResizeRestart $process.ExitCode (($output.GetAwaiter().GetResult() + $errors.GetAwaiter().GetResult()).Trim())
    } finally { $process.Dispose() }
}

function ConvertFrom-VirtualResizeRestart([int]$Code, [string]$Detail) {
    if ($Code -eq 0) { return 'Applied' }
    if ($Code -eq 3010) { return 'RestartRequired' }
    throw ((Get-SetupText PnpRestartFailed @($Code)) + $(if ($Detail) { " $Detail" }))
}

function Set-InstalledVirtualPairs([ValidateRange(1,12)][int]$Pairs, [string]$BackupRoot = $Backups) {
    Assert-Admin
    $lock = Enter-DeploymentLock
    $registry = $null
    try {
        $status = Get-SetupStatus
        if (-not $status.Ready) { throw (Get-SetupText ResizeNeedsInstall) }
        $instance = $status.Device.InstanceId
        $basePath = Get-InstanceKey $instance
        if (@(Get-Filters $basePath) -notcontains $FilterName) { throw (Get-SetupText ResizeNeedsInstall) }

        $directory = Get-Item -LiteralPath $BackupRoot -Force -ErrorAction SilentlyContinue
        if (-not ($directory -is [IO.DirectoryInfo])) { throw (Get-SetupText NoActiveBackup) }
        while ($directory) {
            if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw (Get-SetupText InvalidBackupPath)
            }
            $directory = $directory.Parent
        }
        $active = Join-Path $BackupRoot 'active.json'
        if (-not (Test-Path -LiteralPath $active -PathType Leaf)) { throw (Get-SetupText NoActiveBackup) }
        $receiptFile = Get-Item -LiteralPath $active -Force
        if (($receiptFile.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $receiptFile.Length -gt 64KB) {
            throw (Get-SetupText InvalidBackupPath)
        }
        $receipt = Get-Content -LiteralPath $active -Raw | ConvertFrom-Json
        if ($receipt.computer -ne $env:COMPUTERNAME -or $receipt.instanceId -ne $instance -or
            -not $receipt.registryRequested -or $receipt.backup -notmatch '^\d{8}-\d{6}-\d{3}-[a-f0-9]{8}$') {
            throw (Get-SetupText WrongReceipt)
        }
        $backup = Join-Path $BackupRoot $receipt.backup
        if ((Get-Item -LiteralPath $backup -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw (Get-SetupText InvalidBackupPath)
        }
        $undo = @(Read-RollbackPlan (Get-RollbackPath $backup $receipt) $receipt)
        $old = New-VirtualProfilePlan $instance $status.VirtualPairs
        $new = New-VirtualProfilePlan $instance $Pairs
        $remove = Compare-VirtualProfilePlan $new $old
        $add = Compare-VirtualProfilePlan $old $new
        $registry = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
        foreach ($tree in $old.Trees) {
            if (-not (Test-Path -LiteralPath "HKLM:\$tree") -or
                -not @($undo | Where-Object { $null -eq $_.Name -and
                    ($tree -eq $_.Key -or $tree.StartsWith($_.Key + '\', [StringComparison]::OrdinalIgnoreCase)) }).Count) {
                throw (Get-SetupText ResizeNeedsInstall)
            }
        }
        foreach ($pin in ($old.Values | Where-Object { $_.Name -eq 'PinNameGuid' })) {
            if ((Get-ItemPropertyValue -LiteralPath "HKLM:\$($pin.Key)" -Name PinNameGuid) -ne $pin.Value) {
                throw (Get-SetupText ResizeNeedsInstall)
            }
        }
        # A previous attempt can have saved the target profile without activating it.
        if ($status.VirtualPairs -eq $Pairs) { return (Invoke-VirtualResizeRestart $instance) }
        $ownedValues = @{}
        foreach ($entry in $undo) {
            if ($null -ne $entry.Name) { $ownedValues["$($entry.Key)|$($entry.Name)"] = $true }
        }
        $ownedTrees = @($undo | Where-Object { $null -eq $_.Name } | ForEach-Object Key)
        foreach ($entry in $remove.Values) {
            if (-not $ownedValues.ContainsKey("$($entry.Key)|$($entry.Name)") -and
                -not @($ownedTrees | Where-Object { $entry.Key -eq $_ -or
                    $entry.Key.StartsWith($_ + '\', [StringComparison]::OrdinalIgnoreCase) }).Count) {
                throw (Get-SetupText ResizeNeedsInstall)
            }
        }
        $validated = [pscustomobject]@{ Trees=[Collections.Generic.List[string]]::new()
            Values=[Collections.Generic.List[object]]::new(); CheckConflicts=$true }
        foreach ($tree in $add.Trees) { Add-PlannedTree $validated $tree }
        foreach ($entry in $add.Values) { Add-PlannedValue $validated $entry.Key $entry.Name $entry.Kind $entry.Value }

        # Commit the expanded stock rollback manifest before introducing any new keys.
        # Existing profiles, names and in-range mixer weights are never rewritten.
        if ($add.Trees.Count -or $add.Values.Count) {
            $manifest = [pscustomobject]@{
                Trees=@(@($undo | Where-Object { $null -eq $_.Name } | ForEach-Object Key) + $add.Trees | Select-Object -Unique)
                Values=@(@($undo | Where-Object { $null -ne $_.Name }) + $add.Values |
                    Group-Object Key,Name | ForEach-Object { $_.Group[0] })
            }
            $file = 'rollback-' + [Guid]::NewGuid().ToString('N') + '.reg'
            $path = Join-Path $backup $file
            Save-RollbackPlan $path $manifest
            $receipt | Add-Member -NotePropertyName rollbackFile -NotePropertyValue $file -Force
            $receipt.rollbackHash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
            Save-Receipt $active $receipt
        }

        $saved = @(
            foreach ($tree in $remove.Trees) { Read-ResizeTree $registry $tree }
            foreach ($entry in $remove.Values) {
                if (@($remove.Trees | Where-Object { $entry.Key -eq $_ -or $entry.Key.StartsWith($_ + '\') }).Count) { continue }
                $key = $registry.OpenSubKey($entry.Key)
                if ($key) {
                    try {
                        if ($key.GetValueNames() -contains $entry.Name) {
                            [pscustomobject]@{ Key=$entry.Key; Name=$entry.Name; Kind=$key.GetValueKind($entry.Name)
                                Value=$key.GetValue($entry.Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
                        }
                    } finally { $key.Dispose() }
                }
            }
        )
        try {
            Remove-VirtualPlan $registry $remove
            Write-Plan $validated
            $restart = Invoke-VirtualResizeRestart $instance
            $receipt | Add-Member -NotePropertyName virtualPairs -NotePropertyValue $Pairs -Force
            Save-Receipt $active $receipt
            return $restart
        } catch {
            $failure = $_
            try {
                Remove-VirtualPlan $registry $validated
                Write-Plan ([pscustomobject]@{ Values=$saved })
                $null = Invoke-VirtualResizeRestart $instance
            } catch {
                throw (Get-SetupText ResizeRollbackFailed @($failure.Exception.Message; $_.Exception.Message))
            }
            throw $failure
        }
    } finally {
        if ($registry) { $registry.Dispose() }
        $lock.ReleaseMutex()
        $lock.Dispose()
    }
}

function Read-RollbackPlan([string]$Path, $Receipt) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '') }
    finally { $sha.Dispose() }
    if ($hash -cne $Receipt.rollbackHash) { throw (Get-SetupText BackupHashMismatch) }
    $lines = [Text.Encoding]::Unicode.GetString($bytes).TrimStart([char]0xFEFF) -split '\r?\n'
    if ($lines[0] -ne 'Windows Registry Editor Version 5.00') { throw (Get-SetupText RollbackFormatInvalid) }
    $deviceRoot = "SYSTEM\CurrentControlSet\Enum\$($Receipt.instanceId)\Device Parameters"
    $mediaIds = foreach ($side in 'plb','rec') { for ($i=0; $i -lt 12; $i++) { Get-MediaId $side $i } }
    $roots = @($mediaIds | ForEach-Object { "$MediaRoot\$_" })
    $roots += "$deviceRoot\Plugin", "$deviceRoot\Config\VirtualChannelProfiles"
    $roots += 'out','in' | ForEach-Object { "$deviceRoot\Config\VirtualChannelProfiles\te_e2x2_vc_$_" }
    $roots += 5..16 | ForEach-Object { "$deviceRoot\Config\SoundDeviceProfiles\plb\sd$_" }
    $roots += 6..17 | ForEach-Object { "$deviceRoot\Config\SoundDeviceProfiles\rec\sd$_" }
    $roots += foreach ($direction in 'out','in') {
        0..23 | ForEach-Object { "$deviceRoot\Config\VirtualChannelProfiles\te_e2x2_vc_$direction\Vchan_$($_.ToString('00'))" }
    }

    $current = ''
    foreach ($line in ($lines | Select-Object -Skip 1)) {
        if ($line.Length -eq 0) { continue }
        if ($line -match '^\[(-?)HKEY_LOCAL_MACHINE\\([^\]]+)\]$') {
            $delete = $Matches[1] -eq '-'
            $current = $Matches[2]
            if ($delete) {
                if ($current -notin $roots) { throw (Get-SetupText RollbackKeyInvalid @($current)) }
                [pscustomobject]@{ Key=$current; Name=$null }
                $current = ''
            }
            continue
        }
        if ($line -notmatch '^"([A-Za-z0-9_]+)"=-$') { throw (Get-SetupText RollbackValueFormatInvalid) }
        $name = $Matches[1]
        $valid = ($current -eq "$deviceRoot\Config" -and $name -eq 'EnablePlugin') -or
            ($current -match ('^' + [regex]::Escape("$deviceRoot\Config") + '\\StreamFormat(?:Out|In)_[0-9]+$') -and $name -eq 'DefaultVirtualChannelProfile') -or
            ($current -eq "$deviceRoot\Plugin" -and $name -match '^(WeightRegistryFormat|Process_VirtIn_(DevOut|VirtOut)|w_VirtIn[0-9]+_(DevOut|VirtOut)[0-9]+)$')
        if (-not $valid) { throw (Get-SetupText RollbackValueInvalid @($current; $name)) }
        [pscustomobject]@{ Key=$current; Name=$name }
    }
}

function Invoke-MixerRollback([string]$BackupRoot) {
    Assert-Admin
    $lock = Enter-DeploymentLock
    try {
        $active = Join-Path $BackupRoot 'active.json'
        if (-not (Test-Path -LiteralPath $active -PathType Leaf)) { throw (Get-SetupText NoActiveBackup) }
        $receipt = Get-Content -LiteralPath $active -Raw | ConvertFrom-Json
        if ($receipt.computer -ne $env:COMPUTERNAME -or $receipt.backup -notmatch '^\d{8}-\d{6}-\d{3}-[a-f0-9]{8}$') {
            throw (Get-SetupText WrongReceipt)
        }
        $instance = Get-InstanceKey $receipt.instanceId
        $present = Get-E2x2Device
        if (-not $present -or $present.InstanceId -ne $receipt.instanceId) {
            throw (Get-SetupText UseOriginalPort)
        }
        $backup = Join-Path $BackupRoot $receipt.backup
        $undo = @(Read-RollbackPlan (Get-RollbackPath $backup $receipt) $receipt)
        if (Test-Path -LiteralPath $ServiceKey) {
            $service = Get-ItemProperty -LiteralPath $ServiceKey
            if (-not $receipt.serviceRequested -or $service.Type -ne 1 -or
                $service.ImagePath -notin @($DriverImagePath, "\SystemRoot\$DriverImagePath")) {
                throw (Get-SetupText ServiceMismatch)
            }
        }
        if ((Test-Path -LiteralPath $DriverFile) -and
            (-not $receipt.fileRequested -or (Get-FileHash -LiteralPath $DriverFile -Algorithm SHA256).Hash -cne $receipt.mixerHash)) {
            throw (Get-SetupText MixerHashMismatch)
        }

        if ($receipt.filterRequested) {
            $filters = @(Get-Filters $instance)
            $remaining = @($filters | Where-Object { $_ -ne $FilterName })
            if ($remaining.Count -ne $filters.Count) {
                if ($remaining.Count) { New-ItemProperty -LiteralPath $instance -Name UpperFilters -PropertyType MultiString -Value ([string[]]$remaining) -Force | Out-Null }
                else { Remove-ItemProperty -LiteralPath $instance -Name UpperFilters }
            }
        }
        if ($receipt.registryRequested) {
            $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
            try {
                foreach ($entry in $undo) {
                    if ($null -eq $entry.Name) { $base.DeleteSubKeyTree($entry.Key, $false); continue }
                    $key = $base.OpenSubKey($entry.Key, $true)
                    if ($key) { try { $key.DeleteValue($entry.Name, $false) } finally { $key.Dispose() } }
                }
            } finally { $base.Dispose() }
        }
        if ($receipt.filterRequested -or $receipt.registryRequested) { Restart-E2x2 $receipt.instanceId }
        if (Test-Path -LiteralPath $ServiceKey) {
            $svc = Get-Service -Name $FilterName
            try {
                if ($svc.Status -ne 'Stopped') {
                    Invoke-NativeChecked sc.exe @('stop', $FilterName)
                    $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(20))
                }
            } finally { $svc.Dispose() }
            Invoke-NativeChecked sc.exe @('delete', $FilterName)
        }
        if (Test-Path -LiteralPath $DriverFile -PathType Leaf) { Remove-Item -LiteralPath $DriverFile }
        Wait-E2x2Endpoints $receipt.playback $receipt.recording
        Move-Item -LiteralPath $active -Destination (Join-Path $backup 'rolled-back.json')
        Write-Host (Get-SetupText StockRestored)
    } finally { $lock.ReleaseMutex(); $lock.Dispose() }
}

function Get-AppShortcutPaths {
    Join-Path ([Environment]::GetFolderPath('Programs')) $ShortcutName
    Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) $ShortcutName
}

function Set-AppStartup([string]$Executable, [bool]$Enabled) {
    if ($Enabled) {
        if (-not (Test-Path -LiteralPath $RunKey)) { New-Item -Path $RunKey -Force | Out-Null }
        New-ItemProperty -LiteralPath $RunKey -Name ToppingEnhanced -PropertyType String -Value ('"' + $Executable + '" --minimized') -Force | Out-Null
    } elseif ($null -ne (Get-ItemProperty -LiteralPath $RunKey -Name ToppingEnhanced -ErrorAction SilentlyContinue)) {
        Remove-ItemProperty -LiteralPath $RunKey -Name ToppingEnhanced
    }
}

function Assert-AppStopped {
    $installed = Join-Path $InstallRoot 'ToppingEnhanced.App.exe'
    $running = @(Get-Process -Name ToppingEnhanced.App -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $installed })
    if ($running.Count) { throw (Get-SetupText CloseMixerFirst) }
}
