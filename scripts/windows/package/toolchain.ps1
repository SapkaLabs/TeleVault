#requires -Version 7.4
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$toolset = '14.51.36231'
$sdk = '10.0.26100.0'
$target = 'x86_64-pc-windows-msvc'

$rust = @(& rustc -vV)
if ($LASTEXITCODE -ne 0 -or $rust -cnotcontains 'commit-hash: 0ef1bc386059596dada8fb65b50425aab2ea637a' -or $rust -cnotcontains "host: $target") {
    throw 'Install the x64 MSVC Rust 1.100.0 toolchain pinned by rust-toolchain.toml.'
}
$cargo = & cargo -V
if ($LASTEXITCODE -ne 0 -or $cargo -cne 'cargo 1.100.0 (3acc79c0c 2026-11-05)') { throw 'Cargo 1.100.0 is required.' }
$node = & node --version
if ($LASTEXITCODE -ne 0 -or $node -cne 'v24.12.0') { throw 'Node 24.12.0 is required.' }
$npm = & npm --version
if ($LASTEXITCODE -ne 0 -or $npm -cne '11.6.2') { throw 'npm 11.6.2 is required.' }

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$installations = @(& $vswhere -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath)
if ($LASTEXITCODE -ne 0) { throw 'Visual Studio toolchain discovery failed.' }
$vs = $installations | Where-Object {
    Test-Path -LiteralPath (Join-Path $_ "VC/Tools/MSVC/$toolset/bin/Hostx64/x64/link.exe") -PathType Leaf
} | Select-Object -First 1
if (!$vs) { throw "MSVC $toolset with Windows SDK $sdk is required." }

$vcvars = Join-Path $vs 'VC/Auxiliary/Build/vcvarsall.bat'
$fields = @('PATH', 'LIB', 'LIBPATH', 'INCLUDE', 'VCToolsInstallDir', 'VCToolsVersion',
    'WindowsSdkDir', 'WindowsSDKVersion', 'UniversalCRTSdkDir', 'UCRTVersion', 'VSCMD_ARG_TGT_ARCH')
$queries = ($fields | ForEach-Object { "set $_" }) -join ' & '
$arguments = "/d /c call ""$vcvars"" x64 $sdk -vcvars_ver=$toolset >nul && ($queries)"
$start = [Diagnostics.ProcessStartInfo]::new('cmd.exe', $arguments)
$start.UseShellExecute = $false
$start.RedirectStandardOutput = $true
$process = [Diagnostics.Process]::Start($start)
try {
    $variables = @{}
    while ($null -ne ($line = $process.StandardOutput.ReadLine())) {
        $parts = $line.Split('=', 2)
        if ($parts.Count -eq 2 -and $fields -contains $parts[0]) { $variables[$parts[0]] = $parts[1] }
    }
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw 'MSVC environment activation failed.' }
} finally {
    $process.Dispose()
}
if ($variables['VCToolsVersion'] -cne $toolset -or $variables['WindowsSDKVersion'].TrimEnd('\') -cne $sdk -or $variables['UCRTVersion'] -cne $sdk) {
    throw 'The pinned MSVC tools and Windows SDK did not activate.'
}
foreach ($name in $variables.Keys) { [Environment]::SetEnvironmentVariable($name, $variables[$name], 'Process') }

$compiler = (Get-Item -LiteralPath (Get-Command cl.exe -CommandType Application).Source).VersionInfo.ProductVersion
$linker = (Get-Item -LiteralPath (Get-Command link.exe -CommandType Application).Source).VersionInfo.ProductVersion
[ordered]@{
    rust = ($rust | Select-Object -First 1)
    cargo = $cargo
    node = $node
    npm = $npm
    msvc = $toolset
    compiler = $compiler
    linker = $linker
    windowsSdk = $sdk
    powershell = $PSVersionTable.PSVersion.ToString()
}
