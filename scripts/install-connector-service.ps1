[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$ConnectorExe)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $ConnectorExe).Path
if ([IO.Path]::GetFileName($exe) -ne 'Connector.exe') { throw 'Select the published Connector.exe.' }
if (Get-Service -Name 'ProductionAgentConnector' -ErrorAction SilentlyContinue) { throw 'Service already exists. Stop and update it explicitly.' }
$configPath = Join-Path (Split-Path -Parent $exe) 'appsettings.Local.json'
if (!(Test-Path -LiteralPath $configPath) -and !(Test-Path -LiteralPath (Join-Path (Split-Path -Parent $exe) 'connector-settings.dpapi'))) { throw 'Configure appsettings.Local.json or connector-settings.dpapi next to Connector.exe first.' }
if (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $exe) 'connector-settings.dpapi')) { Write-Host 'The service account must be the same Windows account that encrypted this connector profile.' }
$credential = Get-Credential -Message 'Dedicated Windows service account with permission to read connector config and SELECT in ERP'
New-Service -Name 'ProductionAgentConnector' -DisplayName 'Production Agent Connector' -BinaryPathName ('"{0}"' -f $exe) -StartupType Automatic -Credential $credential -Description 'Outbound read-only ERP connector'
Write-Host 'Installed but not started. Review account/configuration, then run: Start-Service ProductionAgentConnector'
