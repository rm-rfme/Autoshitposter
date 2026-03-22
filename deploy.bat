@echo off
chcp 65001 >nul
setlocal

set "SCRIPT_DIR=%~dp0"
if "%SCRIPT_DIR:~-1%"=="\" set "SCRIPT_DIR=%SCRIPT_DIR:~0,-1%"

powershell -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%\deploy.ps1"

set "EXITCODE=%ERRORLEVEL%"
if not "%EXITCODE%"=="0" (
  echo.
  echo Deploy failed.
  pause
  exit /b %EXITCODE%
)

echo.
echo Deploy finished successfully.
pause
exit /b 0