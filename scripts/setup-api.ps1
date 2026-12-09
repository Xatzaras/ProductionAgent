[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'local-settings.ps1')
$settings = Read-LocalSettings
if ($null -eq $settings) { $settings = New-ServerSettings }
Write-Host 'KASIDIS - AI API key (SERVER ONLY)'
Write-Host 'The AI key is stored encrypted in .local/server-settings.dpapi, never in the connector.'
$key = Read-Host 'OpenAI API key (Enter keeps existing)' -AsSecureString
try { if ($key.Length -gt 0) { $settings.AiApiKey = Convert-ToPlainText $key } } finally { $key.Dispose() }
if ([string]::IsNullOrWhiteSpace($settings.AiApiKey)) { throw 'Enter an API key to enable AI.' }
$settings.AiModel = Read-Value 'OpenAI model ID (Responses + Structured Outputs)' $settings.AiModel
if ([string]::IsNullOrWhiteSpace($settings.AiModel)) { throw 'A model ID is required.' }
Save-LocalSettings $settings
Write-Host 'Saved on the server side. Restart using START.cmd to apply.'
Read-Host 'Press Enter to close' | Out-Null
