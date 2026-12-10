#Requires -Version 5.1
[CmdletBinding()]
param([Alias('DryRun')][switch]$CheckOnly, [switch]$Rollback, [ValidateSet('auto', 'en', 'ko')][string]$Lang = 'auto')

. (Join-Path $PSScriptRoot 'deployment.ps1') -PreferredLanguage $Lang
$active = Get-ActiveBackupRoot $Backups
if ($CheckOnly) {
    if ($active) {
        $receipt = Get-Content -LiteralPath (Join-Path $active 'active.json') -Raw | ConvertFrom-Json
        $null = Get-InstanceKey $receipt.instanceId
        if ($receipt.backup -notmatch '^\d{8}-\d{6}-\d{3}-[a-f0-9]{8}$') { throw (Get-SetupText InvalidBackupPath) }
        $backup = Join-Path $active $receipt.backup
        $null = Read-RollbackPlan (Get-RollbackPath $backup $receipt) $receipt
    }
    Write-Host (Get-SetupText UninstallCheckOnly @((Format-SetupAvailability ([bool]$active))))
    return
}

Assert-AppStopped
if ($Rollback -and -not $active) { throw (Get-SetupText NoRollbackBackup) }
if ($active -and ($Rollback -or (Confirm-Choice (Get-SetupText ConfirmRollback)))) {
    $rollbackScript = Join-Path $PSScriptRoot 'rollback.ps1'
    if (Test-Admin) { & $rollbackScript -BackupRoot $active -Lang $SetupLanguage }
    else { Invoke-ElevatedScript $rollbackScript @('-BackupRoot', $active, '-Lang', $SetupLanguage) }
}

foreach ($shortcut in (Get-AppShortcutPaths)) {
    if (Test-Path -LiteralPath $shortcut -PathType Leaf) { Remove-Item -LiteralPath $shortcut }
}
Set-AppStartup '' $false
foreach ($name in 'ToppingEnhanced.App.exe', 'uninstall.cmd') {
    $path = Join-Path $InstallRoot $name
    if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path }
}
$scriptTarget = Join-Path $InstallRoot 'scripts'
foreach ($script in $InstalledScripts) {
    $path = Join-Path $scriptTarget $script
    if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path }
}
foreach ($folder in $scriptTarget, $InstallRoot) {
    if ((Test-Path -LiteralPath $folder -PathType Container) -and
        -not (Get-ChildItem -LiteralPath $folder -Force | Select-Object -First 1)) {
        [IO.Directory]::Delete($folder)
    }
}
if (Test-Path -LiteralPath $Backups) { Write-Host (Get-SetupText RetainedBackup @($Backups)) }
Write-Host (Get-SetupText UninstallComplete)
