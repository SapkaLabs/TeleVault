#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$Offline
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$original = (Get-Location).Path
$repository = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$revision = & git -C $repository rev-parse --verify HEAD
if ($LASTEXITCODE -ne 0 -or $revision -cnotmatch '^[0-9a-f]{40}$') { throw 'Could not resolve the source commit.' }
$changes = & git -C $repository status --porcelain --untracked-files=no
if ($LASTEXITCODE -ne 0) { throw 'Could not verify the tracked Git status.' }
if ($changes) { throw 'Commit tracked edits before building a package.' }

$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
[void] (New-Item -ItemType Directory -Path $destination -Force)
$zip = Join-Path $destination "TeleVault-Windows-x64-$($revision.Substring(0,12)).zip"
if ((Test-Path -LiteralPath $zip) -or (Test-Path -LiteralPath "$zip.sha256")) {
    throw 'A package with this commit already exists in the output directory.'
}

$tempParent = [IO.Path]::TrimEndingDirectorySeparator((Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).ProviderPath)
$work = Join-Path $tempParent "TeleVault-build-$([guid]::NewGuid().ToString('N'))"
[void] (New-Item -ItemType Directory -Path $work)
$source = Join-Path $work 'source'
$sourceTar = Join-Path $work 'source.tar'

try {
    [void] (New-Item -ItemType Directory -Path $source)
    & git -C $repository archive --format=tar --output=$sourceTar $revision
    if ($LASTEXITCODE -ne 0) { throw 'Git source export failed.' }
    & tar -xf $sourceTar -C $source
    if ($LASTEXITCODE -ne 0) { throw 'Git source extraction failed.' }
    Set-Location -LiteralPath $source

    $helpers = Join-Path $source 'scripts/windows/package'
    $toolchain = & (Join-Path $helpers 'toolchain.ps1')
    $targetDirectory = Join-Path $work 'target'
    $env:CARGO_TARGET_DIR = $targetDirectory
    $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_LINKER = (Get-Command link.exe -CommandType Application).Source
    $env:CC_x86_64_pc_windows_msvc = (Get-Command cl.exe -CommandType Application).Source
    $env:AR_x86_64_pc_windows_msvc = (Get-Command lib.exe -CommandType Application).Source
    $env:CARGO_PROFILE_RELEASE_OPT_LEVEL = '3'
    $env:CARGO_PROFILE_RELEASE_CODEGEN_UNITS = '16'
    $env:CARGO_PROFILE_RELEASE_LTO = 'false'
    $env:CARGO_PROFILE_RELEASE_DEBUG = 'false'
    $env:CARGO_PROFILE_RELEASE_INCREMENTAL = 'false'
    $env:CARGO_PROFILE_RELEASE_PANIC = 'unwind'
    $env:LIBSQLITE3_SYS_USE_PKG_CONFIG = '0'
    foreach ($name in 'CFLAGS', 'CFLAGS_x86_64_pc_windows_msvc', 'CL', '_CL_', 'LINK', '_LINK_',
        'LIBSQLITE3_FLAGS', 'SQLITE_MAX_COLUMN', 'SQLITE_MAX_EXPR_DEPTH', 'SQLITE_MAX_VARIABLE_NUMBER') {
        Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue
    }

    $cargoCache = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $env:USERPROFILE '.cargo' }
    $sysroot = & rustc --print sysroot
    if ($LASTEXITCODE -ne 0) { throw 'Could not resolve the pinned Rust sysroot.' }
    $env:CARGO_ENCODED_RUSTFLAGS = @(
        '-C', 'target-feature=+crt-static', '-C', 'link-arg=/Brepro', '-C', 'strip=symbols',
        "--remap-path-prefix=$source=/televault",
        "--remap-path-prefix=$cargoCache=/cargo",
        "--remap-path-prefix=$sysroot=/rust-toolchain"
    ) -join [char]31

    $npmFlags = @('--ignore-scripts', '--no-audit', '--no-fund')
    if ($Offline) { $npmFlags += '--offline' }
    & npm ci --prefix web @npmFlags
    if ($LASTEXITCODE -ne 0) { throw 'npm lockfile install failed.' }
    & npm run --prefix web build -- --metafile=dist/package-inputs.json
    if ($LASTEXITCODE -ne 0) { throw 'Reader bundle build failed.' }

    $stage = Join-Path $work 'payload'
    & (Join-Path $helpers 'stage.ps1') -Stage $stage -Revision $revision -TargetDirectory $targetDirectory -Toolchain $toolchain -Offline:$Offline
    & (Join-Path $helpers 'zip.ps1') -Payload $stage -Zip $zip
} finally {
    Set-Location -LiteralPath $original
    $resolved = (Resolve-Path -LiteralPath $work).ProviderPath
    if ($resolved.Equals($work, [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetDirectoryName($resolved).Equals($tempParent, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    } else {
        throw 'Could not verify the temporary build path for cleanup.'
    }
}
