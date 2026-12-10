#Requires -Version 5.1
#Requires -RunAsAdministrator
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Mixer)

. (Join-Path $PSScriptRoot 'deployment.ps1')
$source = (Resolve-Path -LiteralPath $Mixer).ProviderPath
Invoke-MixerDeploy $source $Backups -LegacyBackupRoot (Join-Path $ProjectRoot 'backups')
