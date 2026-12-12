#Requires -Version 5.1
[CmdletBinding()]
param(
    [Alias('DryRun')][switch]$CheckOnly,
    [string]$DriverPath,
    [switch]$DriverStage,
    [switch]$Reinstall,
    [switch]$RestoreLegacyPool,
    [string]$BackupRoot,
    [ValidateSet('auto', 'en', 'ko')][string]$Lang = 'auto',
    [string]$LegacyBackupRoot,
    [ValidateRange(1,12)][int]$VirtualPairs = 12
)

$explicitVirtualPairs = $PSBoundParameters.ContainsKey('VirtualPairs')
. (Join-Path $PSScriptRoot 'deployment.ps1') -PreferredLanguage $Lang -VirtualPairs $VirtualPairs
$legacy = if ($LegacyBackupRoot) { [IO.Path]::GetFullPath($LegacyBackupRoot) } else { Join-Path $ProjectRoot 'backups' }
if ($RestoreLegacyPool) {
    if ($CheckOnly -or $DriverPath -or $DriverStage -or $Reinstall -or $explicitVirtualPairs) {
        throw (Get-SetupText LegacyPoolOptions)
    }
    Assert-Admin
    Assert-AppStopped -AllInstances
    $recoveryRoot = if ($BackupRoot) { [IO.Path]::GetFullPath($BackupRoot) } else { Get-ActiveBackupRoot $Backups $legacy }
    if (-not $recoveryRoot) { throw (Get-SetupText NoActiveBackup) }
    if (-not (Confirm-Choice (Get-SetupText ConfirmLegacyPool))) { return }
    $result = Set-InstalledVirtualPairs -Pairs 12 -RestoreLegacyPool -BackupRoot $recoveryRoot
    if ($result -like 'RestartRequired*') {
        Write-E2x2RestartPending $result
        Write-Host (Get-SetupText LegacyPoolRetryCommand)
    } else { Write-Host (Get-SetupText LegacyPoolRestored) }
    return
}

$runtime = Test-DesktopRuntime
if (-not $runtime) {
    Write-Host (Get-SetupText RuntimeNeeded)
    Write-Host $RuntimeUrl
    if (-not $CheckOnly -and -not $DriverStage) {
        if (Confirm-Choice (Get-SetupText OpenMicrosoft)) { Start-Process $RuntimeUrl }
        if (-not (Confirm-Choice (Get-SetupText ContinueSetup))) { return }
    }
}

$status = Get-SetupStatus
if ($status.Device) {
    Write-Host "E2x2 OTG: $($status.Device.Status) ($($status.Device.InstanceId))"
    if ($status.Driver) { Write-Host "ToppingProUsbAudio.sys: $($status.Driver.Version)" }
    if ($status.Diagnostic) { Write-Host $status.Diagnostic }
    Write-Host (Get-SetupText EndpointCounts @($status.Endpoints.Playback; $status.Endpoints.Recording))
    if ($status.ProvisionedEndpoints) {
        Write-Host (Get-SetupText ProvisionedEndpointCounts @($status.ProvisionedEndpoints.Playback; $status.ProvisionedEndpoints.Recording))
    }
} else { Write-Host (Get-SetupText ConnectDevice) }

if ($CheckOnly) {
    if ($DriverPath) {
        if (-not $status.Driver) { throw (Get-SetupText DriverForComparison) }
        if ([IO.Path]::GetExtension($DriverPath) -eq '.sys') { Assert-MixerBinary $DriverPath $status.Driver.Version }
        elseif ([IO.Path]::GetExtension($DriverPath) -eq '.msi') {
            $signature = Get-AuthenticodeSignature -LiteralPath $DriverPath
            if ($signature.Status -ne 'Valid') { throw (Get-SetupText ValidMsiRequired) }
            Write-Host (Get-SetupText MsiVerified)
        } else { throw (Get-SetupText SelectDriverFile) }
    }
    $action = if ($status.Ready -and -not $Reinstall) { (Get-SetupText AppOnlyAvailable) } else { (Get-SetupText DriverInstallPath) }
    $active = Get-ActiveBackupRoot $Backups $legacy
    Write-Host (Get-SetupText SetupCheckOnly @($action; (Format-SetupAvailability $runtime); (Format-SetupAvailability ([bool]$active))))
    Write-Host (Get-SetupText VirtualPairTarget @($VirtualPairs; ($VirtualPairs + [int]($VirtualPairs -eq 12))))
    if ($status.Ready) {
        $key = if ($status.StreamMixAvailable) { 'StreamMixProvisioned' }
            elseif ($status.ProvisionedEndpoints.StreamMixAvailable) { 'StreamMixAwaitingPins' }
            else { 'StreamMixNotProvisioned' }
        Write-Host (Get-SetupText $key)
    }
    return
}

if ($DriverStage) {
    if (-not $DriverPath -or -not $BackupRoot) { throw (Get-SetupText DriverPathAndBackup) }
    try { Invoke-MixerDeploy $DriverPath $BackupRoot -Reinstall:$Reinstall -LegacyBackupRoot $LegacyBackupRoot -Pairs $VirtualPairs }
    catch { Write-Host $_.Exception.Message; Read-Host (Get-SetupText PressEnter) | Out-Null; throw }
    return
}

$exeName = 'ToppingEnhanced.App.exe'
$exe = Join-Path $ProjectRoot $exeName
$required = @($exe, (Join-Path $ProjectRoot 'uninstall.cmd')) + @($InstalledScripts | ForEach-Object { Join-Path $PSScriptRoot $_ })
foreach ($file in $required) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw (Get-SetupText ExtractZip) }
}
Assert-AppStopped
if ($status.Ready -and -not $Reinstall) {
    if ($explicitVirtualPairs -and $status.VirtualPairs -ne $VirtualPairs) {
        throw (Get-SetupText ResizeFromApp)
    }
    Write-Host (Get-SetupText AppOnlyOption)
    Write-Host (Get-SetupText ReinstallOption)
    $choice = Read-Host (Get-SetupText ChooseOption)
    if ($choice -eq '2') { $Reinstall = $true }
    elseif ($choice -notin '', '1') { return }
}
if (-not $status.Ready -or $Reinstall) {
    if (-not $status.Driver) { throw (Get-SetupText WorkingDeviceAndDriver) }
    if ($Reinstall -and $status.Ready -and -not (Get-ActiveBackupRoot $Backups $legacy)) {
        $previous = (Read-Host (Get-SetupText PreviousBackup)).Trim().Trim('"')
        if (-not $previous) { return }
        $legacy = [IO.Path]::GetFullPath($previous)
        if (-not (Get-ActiveBackupRoot $Backups $legacy)) { throw (Get-SetupText ReceiptMissing) }
    }
    if (-not $DriverPath) { $DriverPath = Read-DriverPath $status.Driver.Version }
    if (-not $DriverPath) { return }

    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
    $extract = Join-Path $tempRoot ('ToppingEnhanced-MSI-' + [Guid]::NewGuid().ToString('N'))
    try {
        $mixer = Resolve-MixerBinary $DriverPath $status.Driver.Version $extract
        if (Test-Admin) {
            Invoke-MixerDeploy $mixer $Backups -Reinstall:$Reinstall -LegacyBackupRoot $legacy -Pairs $VirtualPairs
        } else {
            $arguments = @('-Lang', $SetupLanguage, '-VirtualPairs', $VirtualPairs, '-DriverStage', '-DriverPath', $mixer, '-BackupRoot', $Backups, '-LegacyBackupRoot', $legacy)
            if ($Reinstall) { $arguments += '-Reinstall' }
            Invoke-ElevatedScript $PSCommandPath $arguments
        }
    } finally {
        if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($extract)) -eq $tempRoot -and
            [IO.Path]::GetFileName($extract) -match '^ToppingEnhanced-MSI-[a-f0-9]{32}$' -and
            (Test-Path -LiteralPath $extract -PathType Container)) {
            Remove-Item -LiteralPath $extract -Recurse -Force
        }
    }
}

$desktop = Confirm-Choice (Get-SetupText DesktopShortcut)
$startup = Confirm-Choice (Get-SetupText EnableStartup)
$appPath = Join-Path $InstallRoot $exeName
$scriptTarget = Join-Path $InstallRoot 'scripts'
[IO.Directory]::CreateDirectory($scriptTarget) | Out-Null
if ($ProjectRoot -ne $InstallRoot) {
    foreach ($name in $exeName, 'uninstall.cmd') {
        Copy-Item -LiteralPath (Join-Path $ProjectRoot $name) -Destination (Join-Path $InstallRoot $name) -Force
    }
    foreach ($script in $InstalledScripts) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $script) -Destination (Join-Path $scriptTarget $script) -Force
    }
}
$links = @(Get-AppShortcutPaths)
$shell = New-Object -ComObject WScript.Shell
try {
    $targets = if ($desktop) { $links } else { $links[0] }
    foreach ($path in $targets) {
        $link = $shell.CreateShortcut($path)
        $link.TargetPath = $appPath
        $link.WorkingDirectory = $InstallRoot
        $link.IconLocation = $appPath + ',0'
        $link.Save()
    }
} finally { [Runtime.InteropServices.Marshal]::ReleaseComObject($shell) | Out-Null }
Set-AppStartup $appPath $startup
Write-Host (Get-SetupText SetupComplete)
