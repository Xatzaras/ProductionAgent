[CmdletBinding()]
param([switch]$TrustServerCertificate)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'local-settings.ps1')
Initialize-BuildEnvironment
$server = Read-LocalSettings
if ($null -eq $server) { $server = New-ServerSettings; Save-LocalSettings $server }
$settings = Read-ConnectorSettings
if ($null -eq $settings) {
    $settings = [pscustomobject]@{
        Connector = [pscustomobject]@{ ServerUrl='http://127.0.0.1:5188'; Key=$server.ConnectorKey; Mode='Sql'; StoreIds='1,4,6,7,8'; AllowLocalHttp=$true }
        Sql = [pscustomobject]@{ ConnectionString=''; CompanyId=0; FiscalYearId=0 }
    }
}
Write-Host 'KASIDIS - SQL credentials (CONNECTOR ONLY)'
Write-Host 'Saved beside Connector.exe as connector-settings.dpapi, encrypted for this Windows user.'
Write-Host 'This setup never asks for or stores an AI API key in the connector.'
if ($TrustServerCertificate) {
    Write-Host 'EXPLICIT TLS OPTION: encryption remains enabled, but server certificate verification is disabled for this connector profile.'
    Write-Host 'Use only for a server whose identity you have confirmed. Prefer a trusted SQL certificate for normal operation.'
}
Add-Type -AssemblyName System.Data
$sql = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
# Explicit CLR accessors avoid PowerShell's IDictionary adapter treating property names as SQL keywords.
if (![string]::IsNullOrWhiteSpace($settings.Sql.ConnectionString)) { $sql.set_ConnectionString($settings.Sql.ConnectionString) }
else { $sql.set_DataSource('192.168.0.232'); $sql.set_InitialCatalog('OdyKasidis24_db') }
$sql.set_DataSource((Read-Value 'SQL Server' $sql.get_DataSource()))
$sql.set_InitialCatalog((Read-Value 'Database' $sql.get_InitialCatalog()))
$sql.set_IntegratedSecurity($false)
$sql.set_UserID((Read-Value 'SQL username (read-only account)' $sql.get_UserID()))
$password = Read-Host 'SQL password (Enter keeps existing)' -AsSecureString
try { if ($password.Length -gt 0) { $sql.set_Password((Convert-ToPlainText $password)) } } finally { $password.Dispose() }
if ([string]::IsNullOrWhiteSpace($sql.get_UserID()) -or [string]::IsNullOrEmpty($sql.get_Password())) { throw 'SQL username and password are required.' }
$sql.set_Encrypt($true); $sql.set_TrustServerCertificate([bool]$TrustServerCertificate); $sql.set_PersistSecurityInfo($false); $sql.set_ConnectTimeout(8)
$settings.Sql.ConnectionString=$sql.get_ConnectionString()
$settings.Sql.CompanyId=0; $settings.Sql.FiscalYearId=0
$settings.Connector.Mode='Sql'
Build-App 'Connector'
Save-ConnectorSettings $settings
Write-Host 'Credentials saved in connector. Reading company/year IDs (SELECT only)...'
$scopes = @(Invoke-SqlInspection)
if ($scopes.Count -eq 0) { throw 'No documents found in section 19. Company/year cannot be selected automatically.' }
for ($i=0; $i -lt $scopes.Count; $i++) {
    $s=$scopes[$i]
    Write-Host ("[{0}] Company ID {1} | Fiscal year ID {2} | Documents {3} | Dates {4} to {5}" -f ($i+1),$s.CompanyId,$s.FiscalYearId,$s.DocumentCount,$s.FirstDocument,$s.LastDocument)
}
$selection=0
$answer = Read-Host 'Select row number (review dates; the year ID is not necessarily a calendar year)'
if (![int]::TryParse($answer,[ref]$selection) -or $selection -lt 1 -or $selection -gt $scopes.Count) { throw 'Invalid selection. Run SETUP-CONNECTOR.cmd again; credentials remain saved in the connector.' }
$settings.Sql.CompanyId=[int]$scopes[$selection-1].CompanyId
$settings.Sql.FiscalYearId=[int]$scopes[$selection-1].FiscalYearId
Save-ConnectorSettings $settings
Write-Host 'Saved in connector. Run START.cmd for real SQL data. Do not use START-DEMO.cmd for live data.'
Read-Host 'Press Enter to close' | Out-Null
