@echo off
setlocal
if "%~1"=="" (
  echo Usage: verify-frozen.cmd "isolated-toolchain-directory"
  exit /b 2
)
set "TV_TASK=%~f1"
set "CARGO_HOME=%TV_TASK%\cargo"
set "RUSTUP_HOME=%TV_TASK%\rustup"
set "CARGO_TARGET_DIR=%TV_TASK%\target"
set "CARGO_NET_OFFLINE=true"
set "PATH=%CARGO_HOME%\bin;C:\Program Files (x86)\Microsoft Visual Studio\Installer;%PATH%"
if not exist "%CARGO_HOME%\bin\cargo.exe" exit /b 2
call "C:\Program Files\Microsoft Visual Studio\18\Community\Common7\Tools\VsDevCmd.bat" -no_logo -arch=x64 -host_arch=x64 -vcvars_ver=14.51.36231 -winsdk=10.0.26100.0
if errorlevel 1 exit /b 1
echo VCToolsVersion=%VCToolsVersion%
echo WindowsSDKVersion=%WindowsSDKVersion%
where link.exe
where cl.exe
rustc +1.100.0-x86_64-pc-windows-msvc -Vv
if errorlevel 1 exit /b 1
cargo +1.100.0-x86_64-pc-windows-msvc -Vv
if errorlevel 1 exit /b 1
rustc +1.100.0-x86_64-pc-windows-msvc --edition 2024 --target x86_64-pc-windows-msvc -C linker="C:\Program Files\Microsoft Visual Studio\18\Community\VC\Tools\MSVC\14.51.36231\bin\Hostx64\x64\link.exe" -l crypt32 "%~dp0native-link-smoke.rs" -o "%TV_TASK%\native-link-smoke.exe"
if errorlevel 1 exit /b 1
"%TV_TASK%\native-link-smoke.exe"
if errorlevel 1 exit /b 1
cd /d "%~dp0"
cargo +1.100.0-x86_64-pc-windows-msvc build --frozen --target x86_64-pc-windows-msvc --bins
if errorlevel 1 exit /b 1
"%CARGO_TARGET_DIR%\x86_64-pc-windows-msvc\debug\televault-grammers-tooling-smoke.exe"
exit /b %errorlevel%
