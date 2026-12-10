#Requires -Version 5.1
[CmdletBinding()]
param([string]$BackupRoot, [ValidateSet('auto', 'en', 'ko')][string]$Lang = 'auto')

. (Join-Path $PSScriptRoot 'deployment.ps1') -PreferredLanguage $Lang
if (-not $BackupRoot) { $BackupRoot = Get-ActiveBackupRoot $Backups (Join-Path $ProjectRoot 'backups') }
if (-not $BackupRoot) { throw (Get-SetupText NoActiveBackup) }
Invoke-MixerRollback $BackupRoot
