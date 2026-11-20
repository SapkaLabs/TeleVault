[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][string]$Revision,
    [Parameter(Mandatory)][string]$TargetDirectory,
    [Parameter(Mandatory)][System.Collections.IDictionary]$Toolchain,
    [switch]$Offline
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$target = 'x86_64-pc-windows-msvc'
$source = (Get-Location).Path
$stagePath = [IO.Path]::GetFullPath($Stage)
if (Test-Path -LiteralPath $stagePath) {
    throw 'Choose a new staging directory.'
}
[void] (New-Item -ItemType Directory -Path $stagePath)

function Get-Sha256([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Copy-Notices([string[]]$Paths, [string]$Destination) {
    if ($Paths.Count -eq 0) { throw "Missing redistribution notice for $Destination" }
    $noticePath = Join-Path $stagePath "licenses/$Destination"
    [void] (New-Item -ItemType Directory -Path $noticePath)
    foreach ($path in ($Paths | Sort-Object -Culture en-US -CaseSensitive -Unique)) {
        $leaf = Split-Path -Leaf $path
        Copy-Item -LiteralPath $path -Destination (Join-Path $noticePath $leaf)
        "licenses/$Destination/$leaf"
    }
}

$cargoFlags = @('--locked', '--target', $target, '--no-default-features')
if ($Offline) { $cargoFlags += '--offline' }
$reported = @(& cargo build @cargoFlags --release --bin TeleVault --message-format=json-render-diagnostics)
if ($LASTEXITCODE -ne 0) { throw 'Cargo release build failed.' }
$units = @(
    $reported |
        Where-Object { $_.StartsWith('{') } |
        ConvertFrom-Json |
        Where-Object reason -eq 'compiler-artifact'
)
$metadataFlags = @('--locked', '--format-version', '1', '--filter-platform', $target)
if ($Offline) { $metadataFlags += '--offline' }
$metadata = & cargo metadata @metadataFlags | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw 'Cargo dependency inventory failed.' }
$packageIndex = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
foreach ($package in $metadata.packages) { $packageIndex.Add($package.id, $package) }
$rootPackage = $packageIndex[$metadata.resolve.root]
$crateLicenseNames = '^(LICEN[CS]E|COPYING|COPYRIGHT|NOTICE|UNLICENSE|PATENTS|APACHE|MIT)([._-]|$)'
$grammersSource = 'git+https://codeberg.org/Lonami/grammers.git?rev=e61cf8585e1e9969ab81eda9fb4725a1500e2d86#e61cf8585e1e9969ab81eda9fb4725a1500e2d86'
$rust = @(
    foreach ($group in ($units | Group-Object package_id | Sort-Object Name -Culture en-US -CaseSensitive)) {
        if ($group.Name -eq $rootPackage.id) { continue }
        $package = $packageIndex[$group.Name]
        $directory = Split-Path -Parent $package.manifest_path
        $notices = @(
            Get-ChildItem -LiteralPath $directory -File |
                Where-Object Name -Match $crateLicenseNames |
                Select-Object -ExpandProperty FullName
        )
        if ($notices.Count -eq 0 -and $package.source -ceq $grammersSource) {
            $notices = @(
                'LICENSE-APACHE', 'LICENSE-MIT' | ForEach-Object { Join-Path (Split-Path -Parent $directory) $_ }
            )
        }
        if ($package.license_file) {
            $notices += Join-Path $directory $package.license_file
        }
        $buildUnits = @(
            $group.Group | ForEach-Object {
                [ordered]@{
                    kind = $_.target.kind -join ','
                    features = @($_.features | Sort-Object -Culture en-US -CaseSensitive)
                } | ConvertTo-Json -Compress -Depth 4
            } | Sort-Object -Culture en-US -CaseSensitive -Unique | ConvertFrom-Json
        )
        [ordered]@{
            name = $package.name
            version = $package.version
            source = $package.source
            license = $package.license
            notices = @(Copy-Notices $notices "rust/$($package.name)-$($package.version)")
            buildUnits = $buildUnits
        }
    }
)

$reader = Get-Content -Raw -LiteralPath (Join-Path $source 'web/dist/package-inputs.json') | ConvertFrom-Json
$npmLock = Get-Content -Raw -LiteralPath (Join-Path $source 'web/package-lock.json') | ConvertFrom-Json -AsHashtable
$embedded = @(
    $reader.outputs.'dist/app.js'.inputs.PSObject.Properties.Name |
        ForEach-Object {
            if ($_ -match '^node_modules/((?:@[^/]+/)?[^/]+)/') { $Matches[1] }
        } | Sort-Object -Culture en-US -CaseSensitive -Unique
)
if (!$embedded.Count) { throw 'The reader bundle did not identify its npm inputs.' }
$npm = @(
    foreach ($name in $embedded) {
        $record = $npmLock.packages["node_modules/$name"]
        if (!$record -or !$record.integrity) { throw "Unpinned reader dependency $name" }
        $directory = Join-Path $source "web/node_modules/$name"
        $notices = @(
            Get-ChildItem -LiteralPath $directory -File |
                Where-Object Name -Match $crateLicenseNames |
                Select-Object -ExpandProperty FullName
        )
        [ordered]@{
            name = $name
            version = $record.version
            source = $record.resolved
            integrity = $record.integrity
            notices = @(Copy-Notices $notices "web/$($name.Replace('/','-'))-$($record.version)")
        }
    }
)
$libraryDocs = Join-Path (& rustc --print sysroot) 'share/doc/rust'
$standardLibrary = @(
    Copy-Notices @(Join-Path $libraryDocs 'COPYRIGHT-library.html') 'rust-standard-library'
    Copy-Notices @(Get-ChildItem -LiteralPath (Join-Path $libraryDocs 'licenses') -File | Select-Object -ExpandProperty FullName) 'rust-standard-library/licenses'
)
$sqlitePackage = $metadata.packages | Where-Object name -CEQ 'libsqlite3-sys'
$sqliteSource = Join-Path (Split-Path -Parent $sqlitePackage.manifest_path) 'sqlite3/sqlite3.c'
$sqliteHeader = @(Get-Content -LiteralPath (Join-Path (Split-Path -Parent $sqliteSource) 'sqlite3.h') -TotalCount 10)
$sqliteVersion = Select-String -LiteralPath $sqliteSource -Pattern '^#define SQLITE_VERSION\s+"([^"]+)"' | Select-Object -First 1
if (!$sqliteVersion -or !($sqliteHeader -match 'disclaims copyright')) { throw 'SQLite source metadata changed.' }
$sqliteNoticePath = Join-Path $stagePath 'licenses/SQLite-PUBLIC-DOMAIN.txt'
[IO.File]::WriteAllLines($sqliteNoticePath, @('SQLite public-domain notice', 'https://sqlite.org/copyright.html', '') + $sqliteHeader + '*/')
$executable = Join-Path $TargetDirectory "$target/release/TeleVault.exe"
$dependencies = @(
    & dumpbin.exe /NOLOGO /DEPENDENTS $executable |
        ForEach-Object { if ($_ -match '^\s+([a-zA-Z0-9-_.]+\.dll)$') { $Matches[1].ToLowerInvariant() } } |
        Sort-Object -Culture en-US -Unique
)
if ($LASTEXITCODE -ne 0 -or !$dependencies.Count) { throw 'PE import inspection failed.' }
$systemImports = @(
    'advapi32.dll', 'api-ms-win-core-synch-l1-2-0.dll', 'bcryptprimitives.dll', 'combase.dll',
    'crypt32.dll', 'gdi32.dll', 'kernel32.dll', 'ntdll.dll', 'ole32.dll', 'shell32.dll', 'user32.dll', 'ws2_32.dll'
)
$unexpected = @($dependencies | Where-Object { $_ -cnotin $systemImports })
if ($unexpected.Count) { throw "Unexpected native imports $($unexpected -join ', ')" }
Copy-Item -LiteralPath $executable -Destination (Join-Path $stagePath 'TeleVault.exe')
Copy-Item -LiteralPath (Join-Path $source 'LICENSE') -Destination (Join-Path $stagePath 'LICENSE')
Copy-Item -LiteralPath (Join-Path $source 'scripts/windows/package/README.txt') -Destination (Join-Path $stagePath 'README.txt')
$manifest = [ordered]@{
    version = $rootPackage.version
    revision = $Revision
    target = $target
    toolchain = $Toolchain
    profile = [ordered]@{optLevel = 3; codegenUnits = 16; lto = $false; panic = 'unwind'; crt = 'static'}
    executable = [ordered]@{
        sha256 = Get-Sha256 $executable
        nativeImports = $dependencies
        cRuntime = 'Static MSVC CRT. https://visualstudio.microsoft.com/license-terms/vs2026-ga-visualcpp-v14-redist-runtime/'
        rustStandardLibraryNotices = $standardLibrary
    }
    lockfiles = [ordered]@{
        cargo = Get-Sha256 (Join-Path $source 'Cargo.lock')
        npm = Get-Sha256 (Join-Path $source 'web/package-lock.json')
    }
    readerSha256 = Get-Sha256 (Join-Path $source 'web/dist/app.js')
    sqlite = [ordered]@{
        version = $sqliteVersion.Matches[0].Groups[1].Value
        sha256 = Get-Sha256 $sqliteSource
        notice = 'licenses/SQLite-PUBLIC-DOMAIN.txt'
    }
    rust = $rust
    npm = $npm
}
[IO.File]::WriteAllText((Join-Path $stagePath 'manifest.json'), ($manifest | ConvertTo-Json -Depth 9) + [char]10)
Write-Output "Staged $($rust.Count) Rust dependencies and $($npm.Count) embedded npm dependencies."
