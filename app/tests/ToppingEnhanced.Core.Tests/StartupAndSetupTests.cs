using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using ToppingEnhanced.App;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class StartupAndSetupTests
{
    [Theory]
    [InlineData("--minimized --read-only", true, true)]
    [InlineData("--read-only --minimized", true, true)]
    [InlineData("--tray", true, false)]
    [InlineData("--read-only", false, true)]
    public void ParsesWindowAndReadOnlyFlags(string arguments, bool minimized, bool readOnly)
    {
        Assert.True(StartupOptions.TryParse(arguments.Split(' '), out var options));
        Assert.Equal(minimized, options!.Minimized);
        Assert.Equal(readOnly, options.ReadOnly);
        Assert.Null(options.Rename);
    }

    [Fact]
    public void SeparatesExplicitRenameHelperAndRequiresReadOnlyForSmoke()
    {
        const string id = "{0.0.0.00000000}.{22222222-2222-4222-8222-222222222222}";
        Assert.True(StartupOptions.TryParse(["--rename-endpoint", id, "Studio", "--sd-key", "sd1"], out var helper));
        Assert.Equal("Studio", helper!.Rename!.Name);
        Assert.False(StartupOptions.TryParse(["--read-only", "--rename-endpoint", id, "Studio"], out _));
        Assert.False(StartupOptions.TryParse(["--rename-endpoint", id, "Studio", "--read-only"], out _));
        Assert.False(StartupOptions.TryParse(["--smoke-test"], out _));
        Assert.True(StartupOptions.TryParse(["--read-only", "--smoke-test"], out var smoke));
        Assert.True(smoke!.SmokeTest);
    }

    [Fact]
    public void LoadsOldConfigWithCloseToTrayDefaultAndSavesBothPreferences()
    {
        var folder = Directory.CreateTempSubdirectory("ToppingEnhancedConfigTests-").FullName;
        try
        {
            var store = new ChannelConfigStore(folder);
            Assert.True(store.Load().MinimizeToTrayOnClose);
            store.Save(ChannelConfiguration.Default());
            string file = Path.Combine(folder, "channel-config.json");
            var old = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            old.Remove("MinimizeToTrayOnClose");
            old.Remove("StartWithWindows");
            File.WriteAllText(file, old.ToJsonString());

            Assert.True(store.Load().MinimizeToTrayOnClose);
            Assert.False(store.Load().StartWithWindows);
            store.Save(store.Load() with { StartWithWindows = true, MinimizeToTrayOnClose = false });
            Assert.True(store.Load().StartWithWindows);
            Assert.False(store.Load().MinimizeToTrayOnClose);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task ChecksReleaseScriptSyntaxAndDryRun()
    {
        var output = await RunPowerShell("-File", Path.Combine("scripts", "package-release.ps1"), "-CheckOnly");
        Assert.Contains("CheckOnly", output);
        Assert.Contains("Release scripts parsed successfully", output);
    }

    [Theory]
    [InlineData("ja-JP", "Check only")]
    [InlineData("de-DE", "Check only")]
    [InlineData("ko-KR", "확인 전용")]
    public async Task SetupAndUninstallFollowWindowsLanguage(string culture, string expected)
    {
        string command = $$"""
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [Text.Encoding]::UTF8
            $culture = [Globalization.CultureInfo]::GetCultureInfo('{{culture}}')
            [Globalization.CultureInfo]::DefaultThreadCurrentUICulture = $culture
            [Threading.Thread]::CurrentThread.CurrentUICulture = $culture
            $env:LOCALAPPDATA = Join-Path ([IO.Path]::GetTempPath()) ('ToppingEnhancedLanguage-' + [Guid]::NewGuid())
            function Get-PnpDevice { param([switch]$PresentOnly) }
            function Get-Service { param([string]$Name, $ErrorAction) }
            & .\scripts\setup.ps1 -CheckOnly -LegacyBackupRoot $env:LOCALAPPDATA 6>&1 | ForEach-Object { "setup: $_" }
            & .\scripts\uninstall.ps1 -CheckOnly 6>&1 | ForEach-Object { "uninstall: $_" }
            """;
        var output = await RunPowerShell("-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
        Assert.Contains($"setup: {expected}", output);
        Assert.Contains($"uninstall: {expected}", output);
    }

    [Fact]
    public async Task DeploymentBuildsLegacyPoolsAndCaptureOnlyStreamMixWithoutRegistryAccess()
    {
        const string command = """
            $ErrorActionPreference = 'Stop'
            . .\scripts\deployment.ps1 -PreferredLanguage en
            if ($VirtualPairs -ne 12) { throw 'Deployment must provision twelve pairs by default' }
            function Test-Path { throw 'Registry or filesystem access during pure plan generation' }
            function Get-Item { throw 'Registry access during pure plan generation' }
            $id = 'USB\VID_152A&PID_8756\SYNTHETIC'
            $small = New-VirtualProfilePlan $id 6
            $legacy = New-VirtualProfilePlan $id 12 -LegacySymmetric
            $large = New-VirtualProfilePlan $id
            $a = @($small.Values | Where-Object Name -eq PinNameGuid)
            $b = @($large.Values | Where-Object Name -eq PinNameGuid)
            if ($a.Count -ne 12 -or $b.Count -ne 25 -or @($b.Value | Sort-Object -Unique).Count -ne 25) { throw 'Pin count or GUID collision' }
            foreach ($entry in $b) {
                if ($entry.Value -notmatch '^\{[a-f0-9-]{36}\}$') { throw 'Malformed pin GUID' }
            }
            foreach ($entry in @($legacy.Values | Where-Object Name -eq PinNameGuid) + $a) {
                $expected = $b | Where-Object Key -eq $entry.Key
                if ($expected.Value -ne $entry.Value) { throw 'An original pin changed' }
            }
            if ($a[0].Value -ne '{ed2f6647-563b-8811-ba22-e9e2cd242c4c}') { throw "Original render GUID changed: $($a[0].Value)" }
            foreach ($leaf in 'plb\sd16','rec\sd17','vc_out\Vchan_23','vc_in\Vchan_23') {
                if (-not ($large.Trees | Where-Object { $_.EndsWith($leaf) })) { throw "Missing $leaf" }
                if ($small.Trees | Where-Object { $_.EndsWith($leaf) }) { throw "Unexpected $leaf" }
            }
            $stream = @($b | Where-Object Key -Like '*\rec\sd18')
            if ($stream.Count -ne 1 -or $stream.Value -ne '{701d236d-d774-842e-8883-3bfd394ac194}') { throw 'Incorrect Stream Mix pin' }
            if ($large.Trees -like '*\plb\sd17' -or $large.Trees -match '\\te_e2x2_vc_out\\Vchan_2[45]$') { throw 'Unexpected render pair' }
            $streamName = $large.Values | Where-Object { $_.Key -eq $stream.Key -and $_.Name -eq 'DisplayName' }
            if ($streamName.Value -cne 'Stream Mix') { throw 'Incorrect recording name' }
            foreach ($side in 0..1) {
                $vchan = $large.Values | Where-Object Key -Like "*\te_e2x2_vc_in\Vchan_$(24 + $side)"
                if (($vchan | Where-Object Name -eq ExposeToAsio).Value -ne 0 -or
                    ($vchan | Where-Object Name -eq Hidden).Value -ne 0 -or
                    ($vchan | Where-Object Name -eq ChannelName).Value -ne "Stream Mix $(@('L','R')[$side])") {
                    throw 'Incorrect Stream Mix virtual capture descriptor'
                }
                $loc = $large.Values | Where-Object Key -eq "$($stream.Key)\Loc_0$side"
                if (($loc | Where-Object Name -eq ChannelIndex).Value -ne (24 + $side) -or
                    ($loc | Where-Object Name -eq Virtual).Value -ne 1) { throw 'Incorrect Stream Mix channel mapping' }
            }
            foreach ($scenario in @(@{ Plan = $small; Channels = 12; Captures = 12 },
                    @{ Plan = $legacy; Channels = 24; Captures = 24 }, @{ Plan = $large; Channels = 24; Captures = 26 })) {
                $loopbacks = @($scenario.Plan.Values | Where-Object Name -Match '^w_VirtIn\d+_VirtOut\d+$')
                if ($loopbacks.Count -ne $scenario.Channels * $scenario.Captures) { throw 'Incomplete virtual loopback matrix' }
                foreach ($entry in $loopbacks) {
                    if ($entry.Name -notmatch '^w_VirtIn(\d+)_VirtOut(\d+)$' -or
                        [int]$Matches[1] -ge $scenario.Channels -or [int]$Matches[2] -ge $scenario.Captures) {
                        throw "Out-of-range virtual route: $($entry.Name)"
                    }
                    if ([BitConverter]::ToUInt32($entry.Value, 0) -ne 0) { throw "Loopback starts enabled: $($entry.Name)" }
                }
                $playback = @($scenario.Plan.Values | Where-Object Name -Match '^w_VirtIn\d+_DevOut\d+$')
                if ($playback.Count -ne $scenario.Channels * 8) { throw 'Incomplete playback matrix' }
                foreach ($entry in $playback) {
                    if ($entry.Name -notmatch '^w_VirtIn(\d+)_DevOut(\d+)$') { throw "Unexpected route: $($entry.Name)" }
                    $expected = if (([int]$Matches[1] % 2) -eq [int]$Matches[2]) { 0x01000000 } else { 0 }
                    if ([BitConverter]::ToUInt32($entry.Value, 0) -ne $expected) { throw "Wrong playback gain: $($entry.Name)" }
                }
            }
            $delta = Compare-VirtualProfilePlan $small $large
            $undo = Compare-VirtualProfilePlan $large $small
            if ($delta.Trees.Count -ne 52 -or $undo.Trees.Count -ne 0 -or $undo.Values.Count -ne 0) { throw 'Incorrect smaller pool upgrade' }
            $delta = Compare-VirtualProfilePlan $legacy $large
            $undo = Compare-VirtualProfilePlan $large $legacy
            if ($delta.Trees.Count -ne 4 -or $delta.Values.Count -ne 64 -or $undo.Trees.Count -ne 0 -or $undo.Values.Count -ne 0) {
                throw 'Same-render-count upgrade changed the ordinary pool'
            }
            'Synthetic legacy and Stream Mix profiles verified'
            """;
        var output = await RunPowerShell("-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
        Assert.Contains("Synthetic legacy and Stream Mix profiles verified", output);
        var embedded = ToppingEnhanced.App.VirtualPairDeployment.EmbeddedPlanScript(12) +
            "\n(New-VirtualProfilePlan 'USB\\VID_152A&PID_8756\\SYNTHETIC').Trees.Count";
        var standalone = await RunPowerShellWithInput(embedded, "-Command",
            "$ErrorActionPreference = 'Stop'; [Console]::InputEncoding = [Text.Encoding]::UTF8; & ([ScriptBlock]::Create([Console]::In.ReadToEnd()))");
        Assert.Equal("100", standalone.Trim());
    }

    [Fact]
    public async Task SetupSeparatesProvisionedPoolsAndLivePinsFromVisibleWindowsEndpoints()
    {
        const string command = """
            . .\scripts\deployment.ps1 -PreferredLanguage en
            $id = 'USB\VID_152A&PID_8756\SYNTHETIC'
            $ks = 'TUSBAUDIO_ENUM\VID_152A&PID_8756&KS\SYNTHETIC'
            $foreign = 'TUSBAUDIO_ENUM\VID_152A&PID_8756&KS\OTHER'
            $config = (Get-InstanceKey $id) + '\Device Parameters\Config'
            function Get-E2x2Device { [pscustomobject]@{ InstanceId=$id; Status='OK' } }
            function Get-ToppingDriver { [pscustomobject]@{ Version='5.74.0.0' } }
            function Get-Service { [pscustomobject]@{ Status='Running' } }
            function Get-Filters { if ($filterPresent) { $FilterName } }
            function Get-PnpDevice([string]$Class, [switch]$PresentOnly) {
                if (-not $PresentOnly) { throw 'Unexpected request for cached PnP records' }
                if ($Class -eq 'AudioEndpoint') {
                    foreach ($side in 0,1) {
                        $count = if ($side -eq 0) { $visiblePlayback } else { $visibleCapture }
                        for ($i=0; $i -lt $count; $i++) {
                            [pscustomobject]@{ InstanceId="SWD\MMDEVAPI\{0.0.$side.00000000}\$i" }
                        }
                    }
                    [pscustomobject]@{ InstanceId='SWD\MMDEVAPI\{0.0.1.00000000}\OTHER' }
                } else {
                    foreach ($instance in $ks, $foreign) { [pscustomobject]@{ InstanceId=$instance; Status='OK' } }
                }
            }
            function Get-PnpDeviceProperty([string[]]$InstanceId, [string]$KeyName) {
                if ($KeyName -ne 'DEVPKEY_Device_Parent') { throw 'Unexpected PnP property' }
                foreach ($instance in $InstanceId) {
                    $parent = if ($instance -eq $ks) { $id }
                        elseif ($instance -eq $foreign) { 'USB\VID_152A&PID_8756\OTHER' }
                        elseif ($instance.EndsWith('\OTHER')) { $foreign } else { $ks }
                    [pscustomobject]@{ InstanceId=$instance; Data=$parent }
                }
            }
            function Get-ChildItem([string]$LiteralPath) {
                if (-not $LiteralPath.StartsWith($config)) { throw 'Unexpected registry query' }
                $names = switch -Regex ($LiteralPath.Substring($config.Length)) {
                    '^$' { 'StreamFormatOut_01'; 'StreamFormatIn_01' }
                    'SoundDeviceProfiles\\plb$' { 1..$provisionedPlayback | ForEach-Object { "sd$_" } }
                    'SoundDeviceProfiles\\rec$' {
                        1..$provisionedCapture | ForEach-Object { if ($fault -eq 'MissingProfile' -and $_ -eq 8) { 'sd99' } else { "sd$_" } }
                    }
                    'SoundDeviceProfiles\\(plb|rec)\\sd\d+$' { 'Loc_00'; 'Loc_01' }
                    'VirtualChannelProfiles\\te_e2x2_vc_out$' { 0..(2 * ($provisionedPlayback - 4) - 1) | ForEach-Object { 'Vchan_{0:00}' -f $_ } }
                    'VirtualChannelProfiles\\te_e2x2_vc_in$' { 0..(2 * ($provisionedCapture - 5) - 1) | ForEach-Object { 'Vchan_{0:00}' -f $_ } }
                    default { throw 'Unexpected registry path' }
                }
                foreach ($name in $names) { [pscustomobject]@{ PSChildName=$name } }
            }
            function Get-ItemPropertyValue([string]$LiteralPath, [string]$Name) {
                if (-not $LiteralPath.StartsWith($config)) { throw 'Unexpected registry query' }
                if ($Name -eq 'DefaultVirtualChannelProfile') {
                    if ($fault -eq 'ForeignFormat') { return 'unrelated' }
                    if ($LiteralPath -like '*StreamFormatOut*') { return 'te_e2x2_vc_out' }
                    return 'te_e2x2_vc_in'
                }
                if ($Name -ne 'PinNameGuid' -or $LiteralPath -notmatch '\\(plb|rec)\\sd(\d+)$') { throw 'Unexpected registry value' }
                $folder = $Matches[1]; $profile = [int]$Matches[2]
                if (($fault -eq 'ForeignStreamPin' -and $profile -eq 18) -or ($fault -eq 'ForeignOrdinaryPin' -and $profile -eq 6)) {
                    return '{00000000-0000-0000-0000-000000000000}'
                }
                $first = if ($folder -eq 'plb') { 5 } else { 6 }
                Get-MediaId $folder ($profile - $first)
            }
            function Get-ItemProperty([string]$LiteralPath) {
                if (-not $LiteralPath.StartsWith($config) -or $LiteralPath -notmatch '\\(plb|rec)\\sd(\d+)\\Loc_0([01])$') {
                    throw 'Unexpected location lookup'
                }
                $stock = if ($Matches[1] -eq 'plb') { 4 } else { 5 }
                $profile = [int]$Matches[2]; $lane = [int]$Matches[3]
                $virtual = $profile -gt $stock
                $first = if ($virtual) { 2 * ($profile - $stock - 1) } else { 2 * ($profile - 1) }
                if ($fault -eq 'InvalidStreamMapping' -and $profile -eq 18) { $first = 22 }
                [pscustomobject]@{ ChannelIndex=$first + $lane; Virtual=[int]$virtual }
            }
            function Get-E2x2LivePinProfiles([string[]]$KsInstances) {
                $lines = foreach ($flow in 'out','in') {
                    $stock, $count = if ($flow -eq 'out') { 4, $livePlayback } else { 5, $liveCapture }
                    for ($i=1; $i -le $count; $i++) {
                        $kind,$start = if ($i -le $stock) { 'c', (2 * ($i - 1)) } else { 'v', (2 * ($i - $stock - 1)) }
                        $sample = if ($fault -eq 'MalformedLivePin' -and $i -eq 18) { 22 } else { $start }
                        "Localized label: \\?\$($ks.Replace('\','#'))#$AudioInterfaceClass\pcm_$($flow)_01_$($kind)_$($sample.ToString('00'))_sd$($i)_44100"
                    }
                }
                # A foreign USB instance's ready sd18 must never satisfy the target's check.
                $lines += "\\?\$($foreign.Replace('\','#'))#$AudioInterfaceClass\pcm_in_01_v_24_sd18_44100"
                ConvertFrom-E2x2PinPaths $lines $KsInstances
            }

            $filterPresent = $true
            foreach ($scenario in @(@(10,11,7,5,10,11,6,$true),
                    @(16,17,16,5,16,17,12,$true), @(16,17,4,5,16,17,12,$true),
                    @(16,18,4,5,16,18,12,$true), @(16,18,16,5,16,17,12,$false))) {
                $provisionedPlayback,$provisionedCapture,$visiblePlayback,$visibleCapture,$livePlayback,$liveCapture,$pairs,$matches = $scenario
                $status = Get-SetupStatus
                if (-not $status.Ready -or $status.VirtualPairs -ne $pairs -or $status.LiveTopologyMatches -ne $matches -or
                    $status.Endpoints.Playback -ne $visiblePlayback -or $status.Endpoints.Recording -ne $visibleCapture -or
                    $status.StreamMixAvailable -ne ($provisionedCapture -eq 18 -and $matches)) {
                    throw 'Hidden endpoints changed the provisioned status'
                }
            }
            foreach ($fault in 'MissingProfile','ForeignStreamPin','ForeignOrdinaryPin','ForeignFormat','InvalidStreamMapping') {
                if ((Get-SetupStatus).Ready) { throw "Accepted malformed registry layout: $fault" }
            }
            $fault = ''
            $filterPresent = $false
            if ((Get-SetupStatus).Ready) { throw 'Accepted profile without its mixer filter' }
            $filterPresent = $true
            try {
                Wait-E2x2Endpoints $id 16 18 -TimeoutSeconds 0
                throw 'Accepted stale 16/17 pins after a 16/18 registry update'
            } catch {
                if ($_.Exception.Message -ne (Get-SetupText EndpointCheckFailed @(16;16;17;18))) { throw }
            }
            $liveCapture = 18
            $fault = 'MalformedLivePin'
            if ((Get-SetupStatus).StreamMixAvailable) { throw 'Accepted wrong Stream Mix live pin index' }
            $fault = ''
            Wait-E2x2Endpoints $id 16 18 -TimeoutSeconds 0
            $livePlayback = 4; $liveCapture = 5
            Wait-E2x2Endpoints $id 4 5 -TimeoutSeconds 0
            'Mock registry, Windows endpoints and current KS pin layouts verified'
            """;
        var output = await RunPowerShellWithInput(command, "-Command",
            "$ErrorActionPreference = 'Stop'; [Console]::InputEncoding = [Text.Encoding]::UTF8; & ([ScriptBlock]::Create([Console]::In.ReadToEnd()))");
        Assert.Contains("Mock registry, Windows endpoints and current KS pin layouts verified", output);
    }

    [Fact]
    public async Task StreamMixUpgradeBacksUpOnlyNewProfilesAndWeights()
    {
        const string command = """
            . .\scripts\deployment.ps1 -PreferredLanguage en
            $id = 'USB\VID_152A&PID_8756\SYNTHETIC'
            $target = New-VirtualProfilePlan $id 12
            $deviceRoot = "SYSTEM\CurrentControlSet\Enum\$id\Device Parameters"
            $stamp = '20260101-010101-000-01234567'
            $build = Join-Path (Get-Location).Path 'build'
            if ((Test-Path -LiteralPath $build) -and ((Get-Item -LiteralPath $build).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw 'Test workspace is a reparse point'
            }
            $root = Join-Path $build ('setup-test-' + [guid]::NewGuid().ToString('N'))
            $backup = Join-Path $root $stamp
            $active = Join-Path $root 'active.json'
            $stockRollback = Join-Path $backup 'rollback.reg'
            $null = [IO.Directory]::CreateDirectory($backup)
            try {
                function Assert-Admin {}
                function Enter-DeploymentLock {
                    $token = [pscustomobject]@{}
                    $token | Add-Member ScriptMethod ReleaseMutex {}
                    $token | Add-Member ScriptMethod Dispose {}
                    $token
                }
                function Open-VirtualResizeRegistry {
                    $registry = Enter-DeploymentLock
                    $registry | Add-Member ScriptMethod OpenSubKey { return $null }
                    $registry
                }
                function Read-ResizeTree { if (-not $restoring) { throw 'Unexpected read of existing registry tree' } }
                function Get-E2x2Device {
                    [pscustomobject]@{ InstanceId=$recoveryDeviceId; Status='Error' }
                }
                function Get-SetupStatus {
                    if ($restoring) { throw 'Recovery must not require live endpoint enumeration' }
                    [pscustomobject]@{ Ready=$true; Device=[pscustomobject]@{ InstanceId=$id }; VirtualPairs=$oldPairs }
                }
                function Get-Filters { $FilterName }
                function Get-InstalledVirtualPoolLayout {
                    if ($invalidProfile) { return }
                    Get-VirtualPoolLayout (4 + $script:pairs) (5 + $script:pairs + [int]$script:streamMix)
                }
                function Test-Path([string]$LiteralPath, [string]$Path, [string]$PathType) {
                    if ($LiteralPath.StartsWith('HKLM:\')) { return $LiteralPath.Substring(6) -in $script:current.Trees }
                    Microsoft.PowerShell.Management\Test-Path @PSBoundParameters
                }
                function Get-ItemPropertyValue([string]$LiteralPath, [string]$Name) {
                    $entry = $script:current.Values | Where-Object { $_.Key -eq $LiteralPath.Substring(6) -and $_.Name -eq $Name }
                    $entry.Value
                }
                function Remove-VirtualPlan($Registry, $Plan) {
                    if ($restoring) {
                        $expected = Compare-VirtualProfilePlan $legacy $target
                        if ($Plan.Trees.Count -ne $expected.Trees.Count -or $Plan.Values.Count -ne $expected.Values.Count -or
                            @($Plan.Trees | Where-Object { $_ -notin $expected.Trees }).Count) { throw 'Wrong recovery removal scope' }
                        foreach ($entry in $Plan.Values) {
                            if ($legacy.Values | Where-Object { $_.Key -eq $entry.Key -and $_.Name -eq $entry.Name }) {
                                throw 'Recovery would erase a retained mixer setting'
                            }
                        }
                        $script:removals++
                        $script:streamMix = $false
                        $script:pairs = $oldPairs
                        $script:current = $legacy
                        $script:pinsReady = $false
                        return
                    }
                    if ($Plan.Trees.Count -or $Plan.Values.Count) {
                        if ($outcome -ne 'Rejected' -or $Plan.Trees.Count -ne 4 -or $Plan.Values.Count -ne 64) {
                            throw 'Upgrade removed an existing profile or mixer setting'
                        }
                        $script:streamMix = $false
                        $script:current = $legacy
                    }
                }
                function Write-Plan($Plan) {
                    if (-not $Plan.Values.Count) { return }
                    if ($restoring) { throw 'Recovery should preserve the existing legacy settings in place' }
                    $script:writes++
                    $planDelta = Compare-VirtualProfilePlan $legacy $target
                    if ($Plan.Trees.Count -ne $planDelta.Trees.Count -or $Plan.Values.Count -ne $planDelta.Values.Count) {
                        throw 'Unexpected upgrade write scope'
                    }
                    foreach ($entry in $Plan.Values) {
                        if ($legacy.Values | Where-Object { $_.Key -eq $entry.Key -and $_.Name -eq $entry.Name }) {
                            throw 'An existing setting would be overwritten'
                        }
                    }
                    $saved = [IO.File]::ReadAllText($active) | ConvertFrom-Json
                    $entries = @(Read-RollbackPlan (Get-RollbackPath $backup $saved) $saved)
                    foreach ($tree in $Plan.Trees) {
                        if (-not ($entries | Where-Object { $_.Key -eq $tree -and $null -eq $_.Name })) {
                            throw "Rollback did not cover $tree before the write"
                        }
                    }
                    $weights = @($entries | Where-Object Name -Match '^w_VirtIn\d+_VirtOut2[45]$')
                    if ($weights.Count -ne 48) { throw 'Rollback did not cover all new Stream Mix routes' }
                    $script:streamMix = $true
                    $script:pairs = 12
                    $script:current = $target
                }
                function Test-E2x2CurrentPins { $script:pinsReady }
                function Invoke-VirtualResizeRestart {
                    $script:nativeAttempts++
                    if ($outcome -like 'RestartRequired*') { return $outcome }
                    if ($outcome -eq 'Rejected' -and -not $restoring) { throw 'Synthetic native rejection' }
                    'Applied'
                }
                function Wait-E2x2Endpoints([string]$InstanceId, [int]$Playback, [int]$Recording) {
                    if ($restoring) {
                        if ($Playback -ne (4 + $oldPairs) -or $Recording -ne (5 + $oldPairs)) { throw 'Incorrect recovery endpoints' }
                    } elseif ($Playback -ne 16 -or $Recording -ne 18) { throw 'Incorrect endpoint verification target' }
                    if ($outcome -in 'Lagged','Rejected') { throw 'Synthetic endpoint rejection' }
                    $script:pinsReady = $true
                }

                foreach ($scenario in @(@(6,'Applied'), @(12,'RestartRequired'), @(12,'RestartRequired|AudioHost.exe'),
                        @(12,'Lagged'), @(12,'Rejected'))) {
                    $oldPairs, $outcome = $scenario
                    $restoring = $false
                    $invalidProfile = $false
                    $script:removals = 0
                    $script:nativeAttempts = 0
                    $script:pinsReady = $false
                    $legacy = New-VirtualProfilePlan $id $oldPairs -LegacySymmetric
                    $script:current = $legacy
                    $script:pairs = $oldPairs
                    $script:streamMix = $false
                    $script:writes = 0
                    Save-RollbackPlan $stockRollback $legacy
                    $receipt = [pscustomobject]@{ computer=$env:COMPUTERNAME; instanceId=$id; backup=$stamp
                        registryRequested=$true; virtualPairs=$oldPairs
                        rollbackHash=(Get-FileHash -LiteralPath $stockRollback -Algorithm SHA256).Hash }
                    Save-Receipt $active $receipt
                    try {
                        $result = Set-InstalledVirtualPairs -Pairs 12 -BackupRoot $root
                        if ($result -ne $outcome) { throw "Unexpected resize result: $result" }
                    } catch {
                        $expected = if ($outcome -eq 'Rejected') { 'Synthetic native rejection' }
                            elseif ($outcome -eq 'Lagged') { 'Synthetic endpoint rejection' }
                        if ($_.Exception.Message -ne $expected) { throw }
                    }
                    if ($script:writes -ne 1 -or $script:nativeAttempts -ne 1) { throw 'Expected one delta write and one restart attempt' }
                    $saved = [IO.File]::ReadAllText($active) | ConvertFrom-Json
                    if ($outcome -eq 'Rejected') {
                        if ($script:streamMix -or $saved.rollbackHash -ne $receipt.rollbackHash) { throw 'Rollback did not restore the prior state' }
                    } else {
                        if (-not $saved.streamMixAvailable -or $saved.virtualPairs -ne 12) { throw 'Wrong upgraded receipt' }
                        if ($outcome -like 'RestartRequired*' -and -not $saved.restartPending) { throw 'A real pending restart was not recorded' }
                        if ($outcome -eq 'Lagged' -and $saved.restartPending) { throw 'Pin timeout was recorded as a pending restart' }
                        if ($outcome -eq 'RestartRequired') { $script:pinsReady = $true }
                        $expectedAttempts = if ($outcome -eq 'RestartRequired|AudioHost.exe') { 2 } else { 1 }
                        if ($outcome -eq 'RestartRequired|AudioHost.exe') {
                            $outcome = 'Lagged'
                            try { $null = Set-InstalledVirtualPairs -Pairs 12 -BackupRoot $root; throw 'Pin timeout was not reported' }
                            catch { if ($_.Exception.Message -ne 'Synthetic endpoint rejection') { throw } }
                            $afterRetry = [IO.File]::ReadAllText($active) | ConvertFrom-Json
                            if ($afterRetry.restartPending -or $script:nativeAttempts -ne 2) {
                                throw 'A successful retry left the receipt pending after pin timeout'
                            }
                        }
                        $outcome = 'Applied'
                        if ((Set-InstalledVirtualPairs -Pairs 12 -BackupRoot $root) -ne 'Applied' -or
                            $script:writes -ne 1 -or $script:nativeAttempts -ne $expectedAttempts) {
                            throw 'Same-layout request restarted an active pool or rewrote the profile'
                        }
                        $saved = [IO.File]::ReadAllText($active) | ConvertFrom-Json
                        if ($saved.restartPending) { throw 'Verified pins left a stale restart marker' }
                        $receiptHash = (Get-FileHash -LiteralPath $active).Hash
                        $script:pinsReady = $false
                        $outcome = 'Lagged'
                        try { $null = Set-InstalledVirtualPairs -Pairs 12 -BackupRoot $root; throw 'Pin timeout was not reported' }
                        catch { if ($_.Exception.Message -ne 'Synthetic endpoint rejection') { throw } }
                        if ($script:nativeAttempts -ne $expectedAttempts -or $script:writes -ne 1 -or
                            (Get-FileHash -LiteralPath $active).Hash -ne $receiptHash) {
                            throw 'Temporary pin loss restarted the driver or changed the verified receipt'
                        }
                        $script:pinsReady = $true
                        $outcome = 'Applied'
                        if ((Set-InstalledVirtualPairs -Pairs 12 -BackupRoot $root) -ne 'Applied' -or
                            $script:nativeAttempts -ne $expectedAttempts -or (Get-FileHash -LiteralPath $active).Hash -ne $receiptHash) {
                            throw 'A verified pool request changed the device or receipt'
                        }
                        if ($saved.streamMixRecovery.virtualPairs -ne $oldPairs -or
                            $saved.streamMixRecovery.rollbackHash -ne $receipt.rollbackHash) { throw 'Missing recovery receipt' }

                        $restoring = $true
                        $recoveryDeviceId = 'USB\VID_152A&PID_8756\OTHER'
                        try { $null = Set-InstalledVirtualPairs -Pairs 12 -RestoreLegacyPool -BackupRoot $root; throw 'Accepted wrong device' }
                        catch { if ($_.Exception.Message -ne (Get-SetupText WrongReceipt)) { throw } }
                        $recoveryDeviceId = $id
                        $invalidProfile = $true
                        try { $null = Set-InstalledVirtualPairs -Pairs 12 -RestoreLegacyPool -BackupRoot $root; throw 'Accepted wrong registry profile' }
                        catch { if ($_.Exception.Message -ne (Get-SetupText ResizeNeedsInstall)) { throw } }
                        $invalidProfile = $false
                        $bad = [IO.File]::ReadAllText($active) | ConvertFrom-Json
                        $bad.streamMixRecovery.rollbackHash = '0' * 64
                        Save-Receipt $active $bad
                        try { $null = Set-InstalledVirtualPairs -Pairs 12 -RestoreLegacyPool -BackupRoot $root; throw 'Accepted wrong rollback hash' }
                        catch { if ($_.Exception.Message -ne (Get-SetupText BackupHashMismatch)) { throw } }
                        Save-Receipt $active $saved
                        if ($script:removals -ne 0) { throw 'An invalid recovery changed the profile' }

                        $outcome = if ($oldPairs -eq 12) { 'RestartRequired' } else { 'Rejected' }
                        try {
                            $result = Set-InstalledVirtualPairs -Pairs 12 -RestoreLegacyPool -BackupRoot $root
                            if ($outcome -ne 'RestartRequired' -or $result -ne $outcome) { throw 'Unexpected recovery result' }
                        } catch {
                            $expected = Get-SetupText LegacyPoolRestartFailed @('Synthetic endpoint rejection')
                            if ($outcome -ne 'Rejected' -or $_.Exception.Message -ne $expected) { throw }
                        }
                        $restored = [IO.File]::ReadAllText($active) | ConvertFrom-Json
                        if ($restored.streamMixAvailable -or $restored.virtualPairs -ne $oldPairs -or
                            $restored.rollbackHash -ne $receipt.rollbackHash -or -not $restored.streamMixRecovery -or
                            $script:removals -ne 1 -or $script:writes -ne 1) { throw 'Legacy pool did not survive failed restart' }
                        $recoveryAttempts = $script:nativeAttempts + [int]($outcome -eq 'RestartRequired')
                        $outcome = 'Applied'
                        if ((Set-InstalledVirtualPairs -Pairs 12 -RestoreLegacyPool -BackupRoot $root) -ne 'Applied' -or
                            $script:removals -ne 1 -or $script:nativeAttempts -ne $recoveryAttempts) {
                            throw 'Legacy recovery retry repeated registry changes'
                        }
                        $restored = [IO.File]::ReadAllText($active) | ConvertFrom-Json
                        if ($restored.streamMixRecovery) { throw 'Verified recovery was not finalized' }
                    }
                }

                foreach ($invalid in @(
                    "[-HKEY_LOCAL_MACHINE\$deviceRoot\Config\SoundDeviceProfiles\plb\sd17]",
                    "[-HKEY_LOCAL_MACHINE\$deviceRoot\Config\SoundDeviceProfiles\rec\sd19]",
                    "[-HKEY_LOCAL_MACHINE\$MediaRoot\$(Get-MediaId plb 12)]",
                    "[-HKEY_LOCAL_MACHINE\$deviceRoot\Config\VirtualChannelProfiles\te_e2x2_vc_out\Vchan_24]",
                    ("[HKEY_LOCAL_MACHINE\$deviceRoot\Plugin]$([Environment]::NewLine)" + '"w_VirtIn24_VirtOut25"=-'),
                    ("[HKEY_LOCAL_MACHINE\$deviceRoot\Plugin]$([Environment]::NewLine)" + '"w_VirtIn23_VirtOut26"=-')
                )) {
                    [IO.File]::WriteAllLines($stockRollback, [string[]]@('Windows Registry Editor Version 5.00', '', $invalid), [Text.Encoding]::Unicode)
                    $receipt.rollbackHash = (Get-FileHash -LiteralPath $stockRollback -Algorithm SHA256).Hash
                    try { $null = Read-RollbackPlan $stockRollback $receipt; throw 'Accepted out-of-scope rollback' }
                    catch { if ($_.Exception.Message -notlike '*outside the permitted rollback scope*') { throw } }
                }
            } finally {
                foreach ($path in [IO.Directory]::GetFiles($backup)) { [IO.File]::Delete($path) }
                [IO.File]::Delete($active)
                [IO.Directory]::Delete($backup)
                [IO.Directory]::Delete($root)
            }
            'Mock upgrades and rollback scope verified'
            """;
        var output = await RunPowerShellWithInput(command, "-Command",
            "$ErrorActionPreference = 'Stop'; [Console]::InputEncoding = [Text.Encoding]::UTF8; & ([ScriptBlock]::Create([Console]::In.ReadToEnd()))");
        Assert.Contains("Mock upgrades and rollback scope verified", output);
    }

    [Theory]
    [InlineData(@"C:\Build Space\bin\Release\ToppingEnhanced.App.exe", false)]
    [InlineData(@"C:\Published Space\ToppingEnhanced.App.exe", false)]
    [InlineData(@"C:\SDK\dotnet.exe", true)]
    public void VirtualPairHelperKeepsElevationArgumentsAcrossLaunchers(string executable, bool dotnetHost)
    {
        const string assembly = @"C:\Build Space\ToppingEnhanced.App.dll";
        var request = new VirtualPairRequest(12, @"C:\Studio's Backup\backups", Guid.NewGuid(), "ko");
        var start = VirtualPairDeployment.BuildStartInfo(executable, assembly, request);
        Assert.Equal(executable, start.FileName);
        Assert.True(start.UseShellExecute);
        Assert.Equal("runas", start.Verb);
        if (dotnetHost) Assert.Equal(assembly, start.ArgumentList[0]);
        var args = start.ArgumentList.Skip(dotnetHost ? 1 : 0).ToArray();
        Assert.True(VirtualPairDeployment.TryParse(args, out var parsed));
        Assert.Equal(request, parsed);
        Assert.False(VirtualPairDeployment.TryParse(args.Where(arg => arg != "--confirmed").ToArray(), out _));
        args[1] = "13";
        Assert.False(VirtualPairDeployment.TryParse(args, out _));
    }

    [Fact]
    public void FindsMatchingLegacyRollbackReceiptForBothBuilds()
    {
        const string instance = @"USB\VID_152A&PID_8756\SYNTHETIC";
        using var paths = new ResizeTestDirectory();
        string project = Path.Combine(paths.Root, "project");
        string local = Path.Combine(paths.Root, "local");
        Directory.CreateDirectory(Path.Combine(project, "app"));
        Directory.CreateDirectory(Path.Combine(project, "scripts"));
        File.WriteAllText(Path.Combine(project, "app", "ToppingEnhanced.sln"), "");
        File.WriteAllText(Path.Combine(project, "scripts", "deployment.ps1"), "");
        string legacy = WriteReceipt(Path.Combine(project, "backups"), "STUDIO");
        string canonical = WriteReceipt(Path.Combine(local, "ToppingEnhanced", "backups"), "OTHER");
        string standard = Path.Combine(project, "app", "bin", "Release", "ToppingEnhanced.App.exe");
        string single = Path.Combine(project, "dist", "ToppingEnhanced.App.exe");
        Assert.Equal(legacy, VirtualPairDeployment.FindBackupRoot(local, standard, paths.Root, instance, "STUDIO"));
        Assert.Equal(legacy, VirtualPairDeployment.FindBackupRoot(local, single, paths.Root, instance, "STUDIO"));
        Assert.Null(VirtualPairDeployment.FindBackupRoot(local, single, paths.Root, instance + "2", "STUDIO"));
        Assert.Equal(canonical, VirtualPairDeployment.FindBackupRoot(local, single, paths.Root, instance, "OTHER"));

        static string WriteReceipt(string directory, string computer)
        {
            Directory.CreateDirectory(directory);
            var receipt = new JsonObject { ["registryRequested"] = true, ["instanceId"] = instance, ["computer"] = computer };
            File.WriteAllText(Path.Combine(directory, "active.json"), receipt.ToJsonString());
            return directory;
        }
    }

    [Fact]
    public async Task DistinguishesSuccessfulRestartRebootRequiredAndNativeFailure()
    {
        const string command = """
            $ErrorActionPreference = 'Stop'
            . .\scripts\deployment.ps1 -PreferredLanguage en
            ConvertFrom-VirtualResizeRestart 0 ''
            ConvertFrom-VirtualResizeRestart 3010 'restart needed'
            try { ConvertFrom-VirtualResizeRestart 5 'synthetic native error' }
            catch { $_.Exception.Message }
            """;
        var output = await RunPowerShell("-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Equal("Applied", lines[0]);
        Assert.Equal("RestartRequired", lines[1]);
        Assert.Contains("5", lines[2]);
        Assert.Contains("synthetic native error", lines[2]);
    }

    [Fact]
    public async Task CorrelatesRestartVetoAndPromptsOnlyForExplicitSoftwareRetry()
    {
        const string command = """
            . .\scripts\deployment.ps1 -PreferredLanguage en
            $id = 'USB\VID_152A&PID_8756\SYNTHETIC'
            $other = 'USB\VID_152A&PID_8756\OTHER'
            $start = [DateTime]::new(2026,1,1,12,00,00)
            $finish = $start.AddSeconds(1)
            function New-Veto([string]$Device, [DateTime]$Time, [string]$Process) {
                $name = [Security.SecurityElement]::Escape($Process)
                $xml = "<Event><EventData><Data Name='DeviceInstance'>$([Security.SecurityElement]::Escape($Device))</Data><Data Name='ProcessName'>$name</Data></EventData></Event>"
                $event = [pscustomobject]@{ TimeCreated=$Time; Payload=$xml }
                $event | Add-Member ScriptMethod ToXml { $this.Payload }
                $event
            }
            $stale = New-Veto $id $start.AddSeconds(-1) '\Device\Volume\Apps\Stale.exe'
            $unrelated = New-Veto $other $start '\Device\Volume\Apps\Other.exe'
            $valid = New-Veto $id $start.AddMilliseconds(500) '\Device\Volume\Apps\AudioHost.exe'
            $unsafe = New-Veto $id $start 'invalid|name.exe'
            $future = New-Veto $id $finish.AddSeconds(1) '\Device\Volume\Apps\Future.exe'
            function Get-WinEvent([hashtable]$FilterHashtable) {
                if ($FilterHashtable.LogName -ne 'System' -or $FilterHashtable.ProviderName -ne 'Microsoft-Windows-Kernel-PnP' -or
                    $FilterHashtable.Id -ne 225 -or $FilterHashtable.StartTime -ne $start -or $FilterHashtable.EndTime -ne $finish) {
                    throw 'Unscoped event lookup'
                }
                $events
            }

            $events = @($future,$stale,$unrelated,$valid)
            $veto = Get-E2x2RestartVeto $id $start $finish
            foreach ($code in 1,32,170,2404,3010) {
                if ((ConvertFrom-VirtualResizeRestart $code '' $veto) -cne 'RestartRequired|AudioHost.exe') {
                    throw "Incorrect veto result for $code"
                }
            }
            try { $null = ConvertFrom-VirtualResizeRestart 5 'access denied' $veto; throw 'Masked native failure' }
            catch { if ($_.Exception.Message -notlike '*exit code 5*access denied*') { throw } }

            $events = @($stale,$unrelated)
            if (Get-E2x2RestartVeto $id $start $finish) { throw 'Attributed a stale or foreign veto' }
            $events = @($unsafe)
            $veto = Get-E2x2RestartVeto $id $start $finish
            if (-not $veto -or (ConvertFrom-VirtualResizeRestart 3010 '' $veto) -cne 'RestartRequired') {
                throw 'An unsafe process name escaped the generic fallback'
            }
            $tooLong = [pscustomobject]@{ Executable=('a' * 77) + '.exe' }
            if ((ConvertFrom-VirtualResizeRestart 3010 '' $tooLong) -cne 'RestartRequired') { throw 'Overlong blocker escaped fallback' }

            $script:restarts = 0
            $script:prompts = 0
            $script:ready = $true
            $script:receiptWrites = 0
            $receipt = [pscustomobject]@{}
            function Save-Receipt { $script:receiptWrites++ }
            function Test-E2x2CurrentPins { $script:ready }
            function Invoke-VirtualResizeRestart { $script:restarts++; 'RestartRequired|AudioHost.exe' }
            function Confirm-Choice {
                $script:prompts++
                if ($confirmed) { $script:ready = $true }
                return $confirmed
            }
            Restart-E2x2 $id 16 18 $receipt 'synthetic'
            if ($script:restarts -or $script:prompts -or $script:receiptWrites) { throw 'The active layout requested a restart' }
            $script:ready = $false
            $confirmed = $false
            try { Restart-E2x2 $id 16 18 $receipt 'synthetic'; throw 'Should have deferred' }
            catch { if ($_.Exception.Message -ne (Get-SetupText RestartRetryDeferred)) { throw } }
            if ($script:restarts -ne 1 -or $script:prompts -ne 1 -or $script:receiptWrites -ne 1 -or -not $receipt.restartPending) {
                throw 'Retried without confirmation or lost the pending state'
            }
            $confirmed = $true
            Restart-E2x2 $id 16 18
            if ($script:restarts -ne 2 -or $script:prompts -ne 2) { throw 'Restarted after pins had appeared' }
            'Scoped veto and retry verified'
            """;
        var output = await RunPowerShellWithInput(command, "-Command",
            "$ErrorActionPreference = 'Stop'; [Console]::InputEncoding = [Text.Encoding]::UTF8; & ([ScriptBlock]::Create([Console]::In.ReadToEnd()))");
        Assert.Contains("Scoped veto and retry verified", output);
    }

    [Fact]
    public void StatusFileReportsDetailsAndRejectsIncompleteOrContradictoryResults()
    {
        using var paths = new ResizeTestDirectory();
        string path = Path.Combine(paths.Root, "status.json");
        Assert.Equal(new VirtualPairStatus(VirtualPairOutcome.Failed, HelperExitCode: 17),
            VirtualPairDeployment.ReadStatus(path, 17));
        var failure = new VirtualPairStatus(VirtualPairOutcome.Failed, "synthetic restart failure");
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(failure));
        Assert.Equal(failure, VirtualPairDeployment.ReadStatus(path, 1));
        var restart = new VirtualPairStatus(VirtualPairOutcome.RestartRequired);
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(restart));
        Assert.Equal(restart, VirtualPairDeployment.ReadStatus(path, 0));
        Assert.Equal(VirtualPairOutcome.Failed, VirtualPairDeployment.ReadStatus(path, 1).Outcome);
        File.WriteAllText(path, "{");
        Assert.Equal(new VirtualPairStatus(VirtualPairOutcome.Failed, HelperExitCode: 0),
            VirtualPairDeployment.ReadStatus(path, 0));
    }

    [Fact]
    public async Task ResizeWaitsAsynchronouslyForBothHandlesAndTheReconnectBeforeResuming()
    {
        var dsp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hid = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var elevated = new TaskCompletionSource<VirtualPairStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool resumed = false;
        var resize = VirtualResizeLifecycle.RunAsync(() => Task.WhenAll(dsp.Task, hid.Task),
            () => { started.SetResult(); return elevated.Task; },
            () => { reconnecting.SetResult(); return connected.Task; },
            () => resumed = true);
        Assert.False(resize.IsCompleted);
        dsp.SetResult();
        Assert.False(started.Task.IsCompleted);
        hid.SetResult();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(resize.IsCompleted);
        Assert.False(resumed);
        elevated.SetResult(new(VirtualPairOutcome.Applied));
        await reconnecting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(resize.IsCompleted);
        connected.SetResult(true);
        Assert.Equal(new VirtualPairCompletion(new(VirtualPairOutcome.Applied), true), await resize);
        Assert.True(resumed);
    }

    [Fact]
    public async Task ResizeResumesAfterRebootRequiredOrHandleReleaseFailure()
    {
        int resumes = 0;
        var expected = new VirtualPairStatus(VirtualPairOutcome.RestartRequired);
        var result = await VirtualResizeLifecycle.RunAsync(() => Task.CompletedTask, () => Task.FromResult(expected),
            () => throw new InvalidOperationException("Unexpected reconnect probe"), () => resumes++);
        Assert.Equal(new VirtualPairCompletion(expected, false), result);
        await Assert.ThrowsAsync<IOException>(() => VirtualResizeLifecycle.RunAsync(
            () => Task.FromException(new IOException("Synthetic handle error")),
            () => throw new InvalidOperationException("Unexpected elevation"),
            () => throw new InvalidOperationException("Unexpected reconnect probe"), () => resumes++));
        Assert.Equal(2, resumes);
    }

    [Fact]
    public async Task ReenumerationRetriesUntilExpectedCountsOrDeadline()
    {
        int probes = 0;
        Assert.True(await VirtualResizeLifecycle.WaitForReconnectAsync(() => ++probes == 2, TimeSpan.FromSeconds(5)));
        Assert.Equal(2, probes);
        Assert.False(await VirtualResizeLifecycle.WaitForReconnectAsync(() => false, TimeSpan.Zero));
    }

    private sealed class ResizeTestDirectory : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("ToppingEnhancedResize-").FullName;
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private static Task<string> RunPowerShell(params string[] arguments) => RunPowerShellWithInput(null, arguments);

    private static async Task<string> RunPowerShellWithInput(string? input, params string[] arguments)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "scripts", "package-release.ps1")))
            root = root.Parent;
        Assert.NotNull(root);

        var start = new ProcessStartInfo("powershell.exe")
        {
            WorkingDirectory = root.FullName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input is not null,
            StandardInputEncoding = input is null ? null : new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        // Let Windows PowerShell discover its own modules when dotnet runs under PowerShell 7.
        start.Environment.Remove("PSModulePath");
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass" }.Concat(arguments))
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var outputRead = process.StandardOutput.ReadToEndAsync();
        var errorRead = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            if (input is not null)
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(timeout.Token);
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        var output = await outputRead;
        var error = await errorRead;
        Assert.True(process.ExitCode == 0, output + Environment.NewLine + error);
        return output;
    }
}
