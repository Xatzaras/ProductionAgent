[CmdletBinding()]
param([string]$PublishedRoot)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$outputDirectory = Split-Path -Parent $root
$overridePublished = ![string]::IsNullOrWhiteSpace($PublishedRoot)
if ($overridePublished) { $PublishedRoot = (Resolve-Path -LiteralPath $PublishedRoot).Path }
else { $PublishedRoot = Join-Path $root 'deploy' }
function Add-ArchiveFile($archive, $file, [string]$relative) {
    $segments = $relative.Split([IO.Path]::DirectorySeparatorChar)
    if (@($segments | Where-Object { $_ -in @('bin','obj','.local','App_Data') }).Count -gt 0 -or $file.Extension -eq '.pdb' -or
        $file.Name -like '*.dpapi*' -or $file.Name -eq 'appsettings.Local.json') { return }
    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$file.FullName,$relative.Replace('\','/'),[System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
}
function Write-Archive([string]$source, [string]$destination) {
    $resolvedSource = (Resolve-Path -LiteralPath $source).Path
    $temporary = $destination + '.tmp'
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
    $archive = [System.IO.Compression.ZipFile]::Open($temporary,[System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in (Get-ChildItem -LiteralPath $resolvedSource -Recurse -File)) {
            $relative=$file.FullName.Substring($resolvedSource.Length+1)
            if ($overridePublished -and $resolvedSource -eq $root -and $relative.Split([IO.Path]::DirectorySeparatorChar)[0] -eq 'deploy') { continue }
            Add-ArchiveFile $archive $file $relative
        }
        if ($overridePublished -and $resolvedSource -eq $root) {
            foreach ($file in (Get-ChildItem -LiteralPath $PublishedRoot -Recurse -File)) {
                Add-ArchiveFile $archive $file (Join-Path 'deploy' $file.FullName.Substring($PublishedRoot.Length+1))
            }
        }
    } finally { $archive.Dispose() }
    Move-Item -LiteralPath $temporary -Destination $destination -Force
}
Write-Archive $root (Join-Path $outputDirectory 'ProductionAgent-private-project.zip')
Write-Archive (Join-Path $PublishedRoot 'connector') (Join-Path $outputDirectory 'ProductionAgent-connector-only.zip')
Write-Host 'Archives updated. Local credentials and protected profiles excluded.'
