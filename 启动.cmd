@echo off
REM LiveSniffer 启动脚本（开发用）
REM 需要 .NET SDK 11+（Avalonia 12 的 XAML 源生成器依赖 Roslyn 4.14）
set DOTNET_NOLOGO=1
set DOTNET_CLI_TELEMETRY_OPTOUT=1

where dotnet >nul 2>nul
if errorlevel 1 (
  if exist "%USERPROFILE%\.dotnet\dotnet.exe" (
    set "DOTNET_ROOT=%USERPROFILE%\.dotnet"
    set "PATH=%DOTNET_ROOT%;%PATH%"
  ) else (
    echo 未找到 dotnet，请先安装 .NET SDK 11 或更高版本：
    echo   https://dotnet.microsoft.com/download
    pause
    exit /b 1
  )
)

cd /d "%~dp0"
dotnet run --project src\LiveSniffer\LiveSniffer.csproj -c Debug
if errorlevel 1 pause
