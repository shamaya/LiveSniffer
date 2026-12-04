@echo off
REM LiveSniffer 发布脚本：自包含(win-x64) 打包到 dist\LiveSniffer-win-x64，并随附 ffmpeg/ffplay
REM 可用环境变量 FFMPEG_DIR 指定 ffmpeg 所在目录；未指定时自动从 PATH / WinGet 查找。
setlocal enabledelayedexpansion
set DOTNET_NOLOGO=1
set DOTNET_CLI_TELEMETRY_OPTOUT=1

where dotnet >nul 2>nul
if errorlevel 1 (
  if exist "%USERPROFILE%\.dotnet\dotnet.exe" (
    set "DOTNET_ROOT=%USERPROFILE%\.dotnet"
    set "PATH=%DOTNET_ROOT%;%PATH%"
  ) else (
    echo 未找到 dotnet，请先安装 .NET SDK 11 或更高版本。
    pause
    exit /b 1
  )
)

set "OUT=%~dp0dist\LiveSniffer-win-x64"

echo [1/3] 发布自包含程序到 %OUT%
dotnet publish "%~dp0src\LiveSniffer\LiveSniffer.csproj" -c Release -r win-x64 --self-contained true -o "%OUT%"
if errorlevel 1 goto :fail

echo [2/3] 查找 ffmpeg / ffplay
set "FFDIR="
if defined FFMPEG_DIR if exist "%FFMPEG_DIR%\ffmpeg.exe" set "FFDIR=%FFMPEG_DIR%"
if not defined FFDIR (
  for /f "delims=" %%f in ('where ffmpeg.exe 2^>nul') do (
    if not defined FFDIR set "FFDIR=%%~dpf"
  )
)
if not defined FFDIR (
  for /f "delims=" %%f in ('dir /b /s "%LOCALAPPDATA%\Microsoft\WinGet\Packages\Gyan.FFmpeg*\ffmpeg.exe" 2^>nul') do (
    if not defined FFDIR set "FFDIR=%%~dpf"
  )
)

if defined FFDIR (
  mkdir "%OUT%\tools" 2>nul
  copy /Y "%FFDIR%\ffmpeg.exe" "%OUT%\tools\" >nul
  if exist "%FFDIR%\ffplay.exe" copy /Y "%FFDIR%\ffplay.exe" "%OUT%\tools\" >nul
  echo   已复制：%FFDIR%
) else (
  echo   未找到 ffmpeg，跳过内置。程序运行时会从 PATH / 常见目录查找，也可在界面里手动选择。
  echo   如需随包分发，请设置 FFMPEG_DIR 后重新运行本脚本。
)

echo [3/3] 完成
echo.
echo 发布目录：%OUT%
echo 直接运行 LiveSniffer.exe 即可（目标机无需安装 .NET）。
echo 抓包功能需另装 Npcap（https://npcap.com），安装时勾选 WinPcap API 兼容模式。
pause
exit /b 0

:fail
echo.
echo 发布失败，请查看上方错误。
pause
exit /b 1
