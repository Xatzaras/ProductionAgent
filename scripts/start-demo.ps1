[CmdletBinding()]
param([int]$Port = 5188)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$local = Join-Path $projectRoot '.local'
New-Item -ItemType Directory -Force -Path $local | Out-Null
$env:DOTNET_CLI_HOME = Join-Path $local 'dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
function New-DemoKey {
    $bytes = New-Object byte[] 32
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return [Convert]::ToBase64String($bytes)
}
Push-Location $projectRoot
$serverProcess = $null
$connectorProcess = $null
try {
    dotnet build src/Server/Server.csproj -m:1 -nr:false -v:q
    if ($LASTEXITCODE -ne 0) { throw 'Server build failed.' }
    dotnet build src/Connector/Connector.csproj -m:1 -nr:false -v:q
    if ($LASTEXITCODE -ne 0) { throw 'Connector build failed.' }
    $env:Security__UserKey = New-DemoKey
    $env:Security__ConnectorKey = New-DemoKey
    $env:AllowLocalHttp = 'true'
    $env:AllowedStoreIds = '1,4,6,7,8'
    $env:Knowledge__Directory = Join-Path $local 'knowledge'
    $env:ASPNETCORE_URLS = "http://127.0.0.1:$Port"
    $env:Connector__ServerUrl = $env:ASPNETCORE_URLS
    $env:Connector__Key = $env:Security__ConnectorKey
    $env:Connector__Mode = 'Demo'
    $env:Connector__StoreIds = '1,4,6,7,8'
    $env:Connector__AllowLocalHttp = 'true'
    $env:Security__UserKey | Set-Content -LiteralPath (Join-Path $local 'demo-user-key.txt') -Encoding UTF8
    $serverDll = Join-Path $projectRoot 'src/Server/bin/Debug/net10.0/Server.dll'
    $connectorDll = Join-Path $projectRoot 'src/Connector/bin/Debug/net10.0/Connector.dll'
    $serverProcess = Start-Process dotnet -ArgumentList @(('"{0}"' -f $serverDll)) -WorkingDirectory (Join-Path $projectRoot 'src/Server') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $local 'server.log') -RedirectStandardError (Join-Path $local 'server-error.log')
    $connectorProcess = Start-Process dotnet -ArgumentList @(('"{0}"' -f $connectorDll)) -WorkingDirectory $projectRoot -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $local 'connector.log') -RedirectStandardError (Join-Path $local 'connector-error.log')
    Write-Host "Demo: http://127.0.0.1:$Port"
    Write-Host "User key: $env:Security__UserKey"
    Write-Host 'Only synthetic data. Keep this window open. Press Enter to stop.'
    Read-Host | Out-Null
} finally {
    foreach ($process in @($connectorProcess, $serverProcess)) { if ($null -ne $process -and !$process.HasExited) { Stop-Process -Id $process.Id } }
    Pop-Location
}
