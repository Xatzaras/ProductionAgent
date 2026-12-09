# Windows PowerShell 5.1 compatible. Settings are encrypted by DPAPI for this Windows user.
$projectRoot = Split-Path -Parent $PSScriptRoot
$local = Join-Path $projectRoot '.local'
$settingsPath = Join-Path $local 'server-settings.dpapi'
$connectorDirectory = Join-Path $projectRoot 'deploy/connector'
$connectorSettingsPath = Join-Path $connectorDirectory 'connector-settings.dpapi'

function New-ServerSettings {
    return [pscustomobject]@{ AiApiKey=''; AiModel=''; UserKey=(New-AccessKey); ConnectorKey=(New-AccessKey) }
}

function Read-ConnectorSettings {
    if (!(Test-Path -LiteralPath $connectorSettingsPath)) { return $null }
    Add-Type -AssemblyName System.Security
    $encrypted = [Convert]::FromBase64String((Get-Content -LiteralPath $connectorSettingsPath -Raw))
    $clear = [Security.Cryptography.ProtectedData]::Unprotect($encrypted, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
    try { return ([Text.Encoding]::UTF8.GetString($clear) | ConvertFrom-Json) }
    finally { [Array]::Clear($clear, 0, $clear.Length) }
}

function Save-ConnectorSettings($settings) {
    Add-Type -AssemblyName System.Security
    New-Item -ItemType Directory -Force -Path $connectorDirectory | Out-Null
    $clear = [Text.Encoding]::UTF8.GetBytes(($settings | ConvertTo-Json -Depth 6 -Compress))
    try {
        $encrypted = [Security.Cryptography.ProtectedData]::Protect($clear, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
        Set-Content -LiteralPath ($connectorSettingsPath + '.tmp') -Value ([Convert]::ToBase64String($encrypted)) -Encoding ASCII
        Move-Item -LiteralPath ($connectorSettingsPath + '.tmp') -Destination $connectorSettingsPath -Force
    } finally { [Array]::Clear($clear, 0, $clear.Length) }
}

function Convert-ToPlainText([Security.SecureString]$value) {
    $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($value)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
}
function Read-LocalSettings {
    if (!(Test-Path -LiteralPath $settingsPath)) { return $null }
    Add-Type -AssemblyName System.Security
    $stored = (Get-Content -LiteralPath $settingsPath -Raw).Trim()
    $prefix = 'DPAPI-JSON-V1:'
    if ($stored.StartsWith($prefix, [StringComparison]::Ordinal)) {
        $encrypted = [Convert]::FromBase64String($stored.Substring($prefix.Length))
        $encoding = [Text.Encoding]::UTF8
    } elseif ($stored.Length -gt 0 -and $stored.Length % 2 -eq 0 -and $stored -match '\A[0-9a-fA-F]+\z') {
        # Backwards compatibility: Windows PowerShell SecureString DPAPI hex / UTF-16.
        $encrypted = New-Object byte[] ($stored.Length / 2)
        for ($i=0; $i -lt $encrypted.Length; $i++) {
            $encrypted[$i] = [Convert]::ToByte($stored.Substring($i*2,2),16)
        }
        $encoding = [Text.Encoding]::Unicode
    } else { throw 'Unrecognized encrypted server settings format. Existing settings have not been overwritten.' }
    $clear = [Security.Cryptography.ProtectedData]::Unprotect($encrypted, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
    try { return ($encoding.GetString($clear) | ConvertFrom-Json) }
    finally { [Array]::Clear($clear, 0, $clear.Length) }
}
function Save-LocalSettings($settings) {
    Add-Type -AssemblyName System.Security
    New-Item -ItemType Directory -Force -Path $local | Out-Null
    $clear = [Text.Encoding]::UTF8.GetBytes(($settings | ConvertTo-Json -Depth 6 -Compress))
    try {
        $encrypted = [Security.Cryptography.ProtectedData]::Protect($clear, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
        $tempPath = Join-Path $local 'settings.dpapi.tmp'
        Set-Content -LiteralPath $tempPath -Value ('DPAPI-JSON-V1:' + [Convert]::ToBase64String($encrypted)) -Encoding ASCII
        Move-Item -LiteralPath $tempPath -Destination $settingsPath -Force
    } finally { [Array]::Clear($clear, 0, $clear.Length) }
}
function New-AccessKey {
    $bytes = New-Object byte[] 32
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return [Convert]::ToBase64String($bytes)
}
function Read-Value([string]$prompt, [string]$defaultValue) {
    $value = Read-Host "$prompt [$defaultValue]"
    if ([string]::IsNullOrWhiteSpace($value)) { return $defaultValue }
    return $value.Trim()
}
function Initialize-BuildEnvironment {
    New-Item -ItemType Directory -Force -Path $local | Out-Null
    $env:DOTNET_CLI_HOME = Join-Path $local 'dotnet'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $local 'nuget-http'
    $env:NUGET_SCRATCH = Join-Path $local 'nuget-scratch'
}
function Build-App([string]$name) {
    if ($name -eq 'Connector') {
        $staging = Join-Path $local ('connector-build-' + [Guid]::NewGuid().ToString('N'))
        dotnet publish (Join-Path $projectRoot 'src/Connector/Connector.csproj') -c Release -r win-x64 --self-contained false -o $staging -m:1 -nr:false -v:q
        if ($LASTEXITCODE -ne 0) { throw 'Connector publish failed. Stop the previous app and retry.' }
        New-Item -ItemType Directory -Force -Path $connectorDirectory | Out-Null
        Copy-Item -Path (Join-Path $staging '*') -Destination $connectorDirectory -Recurse -Force
    } else {
        dotnet build (Join-Path $projectRoot "src/$name/$name.csproj") -c Release -m:1 -nr:false -v:q
    }
    if ($LASTEXITCODE -ne 0) { throw "$name build failed. Stop the previous app and retry." }
}
function Invoke-SqlInspection([switch]$RequireSelectedScope) {
    $oldValue = $env:Sql__ConnectionString
    try {
        $env:Sql__ConnectionString = $null
        $output = & dotnet (Join-Path $connectorDirectory 'Connector.dll') --inspect-sql
        $exitCode = $LASTEXITCODE
        try { $result = ($output -join "`n") | ConvertFrom-Json }
        catch { throw 'SQL check did not return valid results. Check the connector build.' }
        if ($exitCode -ne 0 -or !$result.ok) {
            if ($result.sqlErrorNumber -eq -2146893019) {
                throw 'SQL TLS certificate is not trusted. Prefer installing the trusted CA/correct SQL certificate. If you have verified this server and explicitly accept skipping certificate verification, run SETUP-CONNECTOR.cmd -TrustServerCertificate. Encryption stays enabled; this does not verify the SQL password.'
            }
            throw "SQL connection/read failed. Type: $($result.errorType); SQL error: $($result.sqlErrorNumber). Check credentials, SELECT permissions, network and SQL TLS certificate. No demo fallback was used."
        }
        if ($RequireSelectedScope -and ($result.selectedCompanyId -le 0 -or $result.selectedFiscalYearId -le 0 -or
            !($result.scopes | Where-Object { $_.CompanyId -eq $result.selectedCompanyId -and $_.FiscalYearId -eq $result.selectedFiscalYearId }))) {
            throw 'Select a valid company/year using SETUP-CONNECTOR.cmd before starting.'
        }
        return @($result.scopes)
    } finally { $env:Sql__ConnectionString = $oldValue }
}
function Start-LocalComponent([string]$name, [hashtable]$variables) {
    $previous = @{}
    try {
        foreach ($entry in $variables.GetEnumerator()) {
            $previous[$entry.Key] = [Environment]::GetEnvironmentVariable($entry.Key, 'Process')
            [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process')
        }
        $dll = Join-Path $projectRoot "src/$name/bin/Release/net10.0/$name.dll"
        if ($name -eq 'Connector') { $dll = Join-Path $connectorDirectory 'Connector.dll' }
        return Start-Process dotnet -ArgumentList @(('"{0}"' -f $dll)) -WorkingDirectory (Join-Path $projectRoot "src/$name") -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $local "$name-live.log") -RedirectStandardError (Join-Path $local "$name-live-error.log")
    } finally {
        foreach ($entry in $previous.GetEnumerator()) { [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process') }
    }
}
