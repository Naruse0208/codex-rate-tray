@echo off
setlocal
title Codex Rate Tray Uninstall
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Uninstall-CodexRateTray.ps1"
set "result=%errorlevel%"
echo.
if not "%result%"=="0" (
  echo Uninstallation failed. Please see the error message above.
) else (
  echo Uninstallation has started.
)
pause
exit /b %result%

