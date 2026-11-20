#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$ExpectedSha256,
    [Parameter(Mandatory)][string]$EvidencePath,
    [ValidateNotNullOrEmpty()][string]$ReaderFixture
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$zip = (Resolve-Path -LiteralPath $Package).Path
$digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
if ($digest -cne $ExpectedSha256.ToLowerInvariant()) { throw 'Package digest differs from the expected value.' }
$report = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($EvidencePath)
if (Test-Path -LiteralPath $report) { throw 'Choose a new evidence file.' }
[void] (New-Item -ItemType Directory -Path (Split-Path -Parent $report) -Force)
$sandbox = (Get-Command wsb.exe -CommandType Application).Source
$tempParent = [IO.Path]::TrimEndingDirectorySeparator((Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).ProviderPath)
$id = [guid]::NewGuid()
$work = Join-Path $tempParent "TeleVault-qualification-$($id.ToString('N'))"
$inputDirectory = Join-Path $work 'input'
$outputDirectory = Join-Path $work 'output'
[void] (New-Item -ItemType Directory -Path $work)
$started = $false
try {
    [void] (New-Item -ItemType Directory -Path $inputDirectory, $outputDirectory)
    Copy-Item -LiteralPath $zip -Destination (Join-Path $inputDirectory 'TeleVault.zip')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'package/guest-launch.ps1') -Destination $inputDirectory
    if ($ReaderFixture) {
        Copy-Item -LiteralPath (Resolve-Path -LiteralPath $ReaderFixture).ProviderPath -Destination (Join-Path $inputDirectory 'reader-fixture.exe')
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'package/guest-reader.ps1') -Destination $inputDirectory
    }
    [IO.File]::WriteAllText((Join-Path $inputDirectory 'digest.txt'), $digest)
    [IO.File]::WriteAllText((Join-Path $inputDirectory 'edge-first-run.cmd'), @'
@echo off
reg.exe add HKLM\SOFTWARE\Policies\Microsoft\Edge /v HideFirstRunExperience /t REG_DWORD /d 1 /f >nul
'@)
    [IO.File]::WriteAllText((Join-Path $inputDirectory 'launch.cmd'), @'
@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\TeleVaultTestInput\guest-launch.ps1
'@)
    $inputXml = [Security.SecurityElement]::Escape($inputDirectory)
    $outputXml = [Security.SecurityElement]::Escape($outputDirectory)
    $configuration = @"
<Configuration>
  <Networking>Disable</Networking>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <MappedFolders>
    <MappedFolder><HostFolder>$inputXml</HostFolder><SandboxFolder>C:\TeleVaultTestInput</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$outputXml</HostFolder><SandboxFolder>C:\TeleVaultTestOutput</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder>
  </MappedFolders>
</Configuration>
"@
    & $sandbox start --id $id --config $configuration --raw | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The disposable Windows Sandbox could not start.' }
    $started = $true
    & $sandbox exec --id $id -r System -c 'C:\TeleVaultTestInput\edge-first-run.cmd' --raw | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The guest Edge first-run test policy failed.' }
    $null = Start-Process -FilePath $sandbox -ArgumentList @('connect', '--id', $id, '--raw') -WindowStyle Hidden -PassThru
    $deadline = [datetime]::UtcNow.AddSeconds(30)
    do {
        $reply = & $sandbox exec --id $id -r ExistingLogin -c 'C:\TeleVaultTestInput\launch.cmd' --raw 2>&1
        if ($LASTEXITCODE -eq 0) { break }
        if ([string]$reply -notmatch '0x80070520') { throw "The guest test command failed. $reply" }
        Start-Sleep -Milliseconds 500
    } while ([datetime]::UtcNow -lt $deadline)
    if ($LASTEXITCODE -ne 0) { throw 'The Windows Sandbox user session did not become ready.' }

    $guestResult = Join-Path $outputDirectory 'result.json'
    if (!(Test-Path -LiteralPath $guestResult -PathType Leaf)) { throw 'The guest did not emit the launch report.' }
    [IO.File]::Copy($guestResult, $report)
    $evidence = Get-Content -Raw -LiteralPath $report | ConvertFrom-Json
    if (!$evidence.passed -or $evidence.packageSha256 -cne $digest) { throw "The clean-host check failed. See $report" }
    $evidence
} finally {
    if ($started) { & $sandbox stop --id $id --raw | Out-Null }
    $resolved = (Resolve-Path -LiteralPath $work).ProviderPath
    if ($resolved.Equals($work, [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetDirectoryName($resolved).Equals($tempParent, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    } else {
        throw 'Could not verify the temporary qualification path for cleanup.'
    }
}
