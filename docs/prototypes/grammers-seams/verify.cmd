@echo off
setlocal
if "%~1"=="" (set "TV_TOOLS=%LOCALAPPDATA%\TeleVaultPlanning\grammers-26") else (set "TV_TOOLS=%~f1")
set "RUSTUP_HOME=%TV_TOOLS%\rustup"
set "CARGO_HOME=%TV_TOOLS%\cargo"
set "CARGO_TARGET_DIR=%TV_TOOLS%\grammers-seams-integrated-target"
set "PATH=%CARGO_HOME%\bin;C:\Program Files (x86)\Microsoft Visual Studio\Installer;%PATH%"
call "C:\Program Files\Microsoft Visual Studio\18\Community\Common7\Tools\VsDevCmd.bat" -no_logo -arch=x64 -host_arch=x64 -vcvars_ver=14.51.36231 -winsdk=10.0.26100.0
if errorlevel 1 exit /b 1
cd /d "%~dp0"
cargo +1.100.0-x86_64-pc-windows-msvc build --frozen --target x86_64-pc-windows-msvc
if errorlevel 1 exit /b 1
"%CARGO_TARGET_DIR%\x86_64-pc-windows-msvc\debug\televault-grammers-seams.exe" %2
exit /b %errorlevel%
