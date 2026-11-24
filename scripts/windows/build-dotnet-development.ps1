[CmdletBinding()]
param([string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if (!$OutputDirectory) {
    $OutputDirectory = Join-Path $source 'scratch/dotnet-development'
}
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) {
    throw "Choose a new output directory. It already exists: $output"
}

Push-Location $source
try {
    $dotnet = 'dotnet'
    if (Test-Path -LiteralPath '.dotnet/dotnet.exe') {
        $dotnet = Join-Path $source '.dotnet/dotnet.exe'
    }

    & npm --prefix web ci --no-audit
    if ($LASTEXITCODE -ne 0) { throw 'Reader dependency installation failed.' }
    & npm --prefix web run build
    if ($LASTEXITCODE -ne 0) { throw 'Reader build failed.' }

    $publish = Join-Path $output 'publish'
    & $dotnet publish dotnet/TeleVault.Desktop/TeleVault.Desktop.csproj -c Release -r win-x64 --self-contained false -p:ContinuousIntegrationBuild=true -p:DebugType=None -o $publish
    if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed.' }
    & $dotnet publish dotnet/TeleVault.Export/TeleVault.Export.csproj -c Release -r win-x64 --self-contained false -p:ContinuousIntegrationBuild=true -p:DebugType=None -o (Join-Path $publish 'tools')
    if ($LASTEXITCODE -ne 0) { throw 'Native export tool publish failed.' }

    Add-Type -AssemblyName System.IO.Compression
    $zipPath = Join-Path $output 'TeleVault-win-x64-development.zip'
    $paths = [string[]](Get-ChildItem -LiteralPath $publish -Recurse -File | ForEach-Object {
        [IO.Path]::GetRelativePath($publish, $_.FullName).Replace('\', '/')
    })
    [Array]::Sort($paths, [StringComparer]::Ordinal)
    $file = [IO.File]::Open($zipPath, [IO.FileMode]::CreateNew)
    try {
        $archive = [IO.Compression.ZipArchive]::new($file, [IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            foreach ($path in $paths) {
                $entry = $archive.CreateEntry($path, [IO.Compression.CompressionLevel]::NoCompression)
                $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
                $stream = [IO.File]::OpenRead((Join-Path $publish $path))
                try {
                    $entryStream = $entry.Open()
                    try { $stream.CopyTo($entryStream) }
                    finally { $entryStream.Dispose() }
                }
                finally { $stream.Dispose() }
            }
        }
        finally { $archive.Dispose() }
    }
    finally { $file.Dispose() }

    $digest = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    "$digest  $([IO.Path]::GetFileName($zipPath))" | Set-Content -LiteralPath "$zipPath.sha256" -Encoding ascii
    Get-Item -LiteralPath $zipPath
    Get-Content -LiteralPath "$zipPath.sha256"
}
finally { Pop-Location }
