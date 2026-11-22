[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $ImagePath
)

$ErrorActionPreference = 'Stop'
$image = Get-Item -LiteralPath $ImagePath -Force
$expectedHash = 'DA70BB467B5178E8F3B19B786CF545EE257B8E38E882E3EF0AFDA83A52DC74FC'
if ($image -isnot [IO.FileInfo] -or $image.Extension -ne '.vhd' -or
    $image.Length -ne 16783872 -or ($image.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Expected the pristine TeleVault #80 disposable VHD.'
}
$directory = $image.Directory
while ($null -ne $directory) {
    if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Stage the fixture on a local path without reparse points.'
    }
    $directory = $directory.Parent
}
$disk = [IO.DriveInfo]::new($image.Directory.Root.FullName)
if ($disk.DriveType -ne [IO.DriveType]::Fixed -or $disk.DriveFormat -ne 'NTFS') {
    throw 'Stage the fixture on a local fixed NTFS volume.'
}
$hash = (Get-FileHash -LiteralPath $image.FullName -Algorithm SHA256).Hash
if ($hash -ne $expectedHash) {
    throw 'The pristine VHD SHA-256 did not match.'
}
foreach ($command in 'Get-DiskImage', 'Mount-DiskImage', 'Dismount-DiskImage', 'Get-Disk', 'Get-Partition', 'Get-Volume') {
    $null = Get-Command -Name $command -Module Storage
}
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
[pscustomobject]@{
    Host = $env:COMPUTERNAME
    Path = $image.FullName
    Bytes = $image.Length
    Sha256 = $hash.ToLowerInvariant()
    HasAdministratorToken = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}
