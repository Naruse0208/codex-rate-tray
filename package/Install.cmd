@echo off
setlocal
title Codex Rate Tray Setup
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-CodexRateTray.ps1"
set "result=%errorlevel%"
echo.
if not "%result%"=="0" (
  echo Installation failed. Please see the error message above.
) else (
  echo You can close this window.
)
pause
exit /b %result%

