[CmdletBinding()]
param([int]$Port = 5188)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'local-settings.ps1')
Initialize-BuildEnvironment
$settings = Read-LocalSettings
if ($null -eq $settings -or !(Test-Path -LiteralPath $connectorSettingsPath)) {
    throw 'Complete SETUP-CONNECTOR.cmd first: SQL login, read available IDs, select company and fiscal year.'
}
if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) { throw "Port $Port is already in use. Stop the previous demo/app using Enter in its window, then retry." }
Build-App 'Server'
Build-App 'Connector'
Write-Host 'Checking LIVE database connection and selected company/year...'
$scopes = @(Invoke-SqlInspection -RequireSelectedScope)
$url = "http://127.0.0.1:$Port"
$serverProcess = $null
$connectorProcess = $null
try {
    $serverProcess = Start-LocalComponent 'Server' @{
        ASPNETCORE_URLS=$url; AllowLocalHttp='true'; AllowedStoreIds='1,4,6,7,8'
        Security__UserKey=$settings.UserKey; Security__ConnectorKey=$settings.ConnectorKey
        AI__ApiKey=$settings.AiApiKey; AI__Model=$settings.AiModel
        Knowledge__Directory=(Join-Path $local 'knowledge')
        Sql__ConnectionString=$null; EntersoftSql__ConnectionString=$null; Sql__CompanyId=$null; Sql__FiscalYearId=$null
        Connector__Key=$null; Connector__Mode=$null
    }
    $connectorProcess = Start-LocalComponent 'Connector' @{
        Connector__ServerUrl=$url; Connector__Key=$settings.ConnectorKey; Connector__Mode='Sql'
        Connector__StoreIds='1,4,6,7,8'; Connector__AllowLocalHttp='true'
        Sql__ConnectionString=$null; EntersoftSql__ConnectionString=$null; Sql__CompanyId=$null; Sql__FiscalYearId=$null
        AI__ApiKey=$null; AI__Model=$null; Security__UserKey=$null; Security__ConnectorKey=$null
    }
    $ready = $false
    for ($i=0; $i -lt 30; $i++) {
        if ($serverProcess.HasExited -or $connectorProcess.HasExited) { throw 'A component stopped. Inspect .local/*-live-error.log.' }
        try {
            $status = Invoke-RestMethod -Uri "$url/api/status" -Headers @{Authorization="Bearer $($settings.UserKey)"} -TimeoutSec 2
            if ($status.connected) { $ready=$true; break }
        } catch { }
        Start-Sleep -Milliseconds 500
    }
    if (!$ready) { throw 'Connector did not become ready. Inspect .local/*-live.log.' }
    Write-Host "LIVE SQL: $url"
    Write-Host "User key: $($settings.UserKey)"
    Write-Host 'Mode: SQL only. No synthetic data and no demo fallback.'
    Write-Host 'Keep this window open. Press Enter to stop.'
    Read-Host | Out-Null
} finally {
    foreach ($process in @($connectorProcess,$serverProcess)) { if ($null -ne $process -and !$process.HasExited) { Stop-Process -Id $process.Id } }
}
