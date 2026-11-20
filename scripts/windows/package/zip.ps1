[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Payload,
    [Parameter(Mandatory)][string]$Zip
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$payloadRoot = (Resolve-Path -LiteralPath $Payload).Path
$zipPath = [IO.Path]::GetFullPath($Zip)
$sidecar = "$zipPath.sha256"
if ((Test-Path -LiteralPath $zipPath) -or (Test-Path -LiteralPath $sidecar)) {
    throw 'Choose a new zip and checksum destination.'
}
$epoch = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
$entries = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($file in Get-ChildItem -LiteralPath $payloadRoot -File -Recurse) {
    $relative = [IO.Path]::GetRelativePath($payloadRoot, $file.FullName).Replace('\','/')
    $entries.Add("TeleVault/$relative", $file.FullName)
}
$temp = "$zipPath.$([Guid]::NewGuid().ToString('N')).tmp"
try {
    $output = [IO.File]::Open($temp, [IO.FileMode]::CreateNew)
    try {
        $archive = [IO.Compression.ZipArchive]::new($output, [IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            foreach ($name in $entries.Keys) {
                $entry = $archive.CreateEntry($name, [IO.Compression.CompressionLevel]::NoCompression)
                $entry.LastWriteTime = $epoch
                $entry.ExternalAttributes = 0
                $inputFile = [IO.File]::OpenRead($entries[$name])
                try {
                    $member = $entry.Open()
                    try { $inputFile.CopyTo($member) } finally { $member.Dispose() }
                } finally { $inputFile.Dispose() }
            }
        } finally { $archive.Dispose() }
    } finally { $output.Dispose() }
    [IO.File]::Move($temp, $zipPath)
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
}
$sha = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($sidecar, "$sha  $([IO.Path]::GetFileName($zipPath))$([char]10)")
[pscustomobject]@{zip = $zipPath; sha256 = $sha; files = $entries.Count}
