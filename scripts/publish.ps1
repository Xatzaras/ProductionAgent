[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Push-Location $projectRoot
try {
    $staging = Join-Path $projectRoot ('.local/publish-' + [Guid]::NewGuid().ToString('N'))
    dotnet publish src/Server/Server.csproj -c Release -o (Join-Path $staging 'server') -m:1 -nr:false -v:q
    if ($LASTEXITCODE -ne 0) { throw 'Server publish failed.' }
    dotnet publish src/Connector/Connector.csproj -c Release -r win-x64 --self-contained false -o (Join-Path $staging 'connector') -m:1 -nr:false -v:q
    if ($LASTEXITCODE -ne 0) { throw 'Connector publish failed.' }
    New-Item -ItemType Directory -Force -Path 'deploy/server','deploy/connector' | Out-Null
    Copy-Item -Path (Join-Path $staging 'server/*') -Destination 'deploy/server' -Recurse -Force
    Copy-Item -Path (Join-Path $staging 'connector/*') -Destination 'deploy/connector' -Recurse -Force
    Write-Host 'deploy/server stays on your server. Only deploy/connector goes to the company.'
    Write-Host 'Both require the .NET 10 ASP.NET Core Runtime. Do not copy the repository or server binaries to the company.'
} finally { Pop-Location }
